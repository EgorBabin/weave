package dev.weave.net

import android.util.Log
import dev.weave.core.Identity
import dev.weave.core.PairedPc
import dev.weave.core.PairedPcStore
import dev.weave.protocol.CloseCodes
import dev.weave.protocol.Envelope
import dev.weave.protocol.HelloBody
import dev.weave.protocol.MessageTypes
import dev.weave.protocol.ProtocolException
import dev.weave.protocol.ProtocolJson
import dev.weave.protocol.bodyAs
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

sealed interface ConnState {
  data object Idle : ConnState
  data object Connecting : ConnState
  data class Connected(val address: String, val since: Long, val hello: HelloBody, val transport: String = "lan") : ConnState
  data class Waiting(val retryAt: Long, val error: String?) : ConnState
  /** The PC no longer knows this phone (it was removed on the PC); pairing again is required. */
  data object NeedsRepair : ConnState
}

/** Keeps one paired PC connected: tries every known address, reconnects with backoff. */
class PcConnection(
  private val context: android.content.Context,
  initial: PairedPc,
  private val identity: Identity,
  private val store: PairedPcStore,
  private val discovery: Discovery,
  private val appVersion: String,
  private val capabilities: () -> List<String>,
  private val onMessage: suspend (PcConnection, Envelope) -> Unit,
  private val onBinary: suspend (PcConnection, ByteArray) -> Unit,
  private val onSession: (PcConnection) -> Unit,
  private val onUnpaired: (String) -> Unit,
) {
  @Volatile var pc: PairedPc = initial
  private val kicks = Channel<Unit>(Channel.CONFLATED)
  private val _state = MutableStateFlow<ConnState>(ConnState.Idle)
  private var job: Job? = null
  @Volatile private var session: Link? = null

  val state: StateFlow<ConnState> = _state.asStateFlow()
  val isConnected: Boolean get() = _state.value is ConnState.Connected

  fun start(scope: CoroutineScope) {
    if (job?.isActive == true) return
    job = scope.launch { loop() }
  }

  fun stop() {
    job?.cancel()
    job = null
    session?.close(1000, "stopping")
    session = null
    _state.value = ConnState.Idle
  }

  /** Reconnect now (network changed, address edited, user tapped "Reconnect"). */
  fun kick() {
    if (_state.value == ConnState.NeedsRepair) return
    kicks.trySend(Unit)
  }

  inline fun <reified T> send(type: String, body: T, replyTo: String? = null): Boolean =
    sendRaw(ProtocolJson.encode(type, body, replyTo))

  fun sendRaw(text: String): Boolean = session?.sendRaw(text) ?: false

  fun sendBinary(data: ByteArray): Boolean = session?.sendBinary(data) ?: false

  fun queueSize(): Long = session?.queueSize() ?: 0

  /** Capabilities the PC announced in its hello. */
  val peerCapabilities: List<String> get() = (state.value as? ConnState.Connected)?.hello?.capabilities ?: emptyList()

  fun supports(capability: String) = capability in peerCapabilities

  /** Addresses to try, best first: manual, mDNS, then previously working / QR addresses. */
  internal fun candidates(): List<String> = buildList {
    pc.manualHost?.takeIf { it.isNotBlank() }?.let { add(it.trim()) }
    discovery.hosts.value[pc.id]?.let { add(it.address) }
    addAll(pc.hosts)
  }.distinct()

  private sealed interface Outcome {
    data class Ended(val hadSession: Boolean) : Outcome
    data class Error(val message: String) : Outcome
    data object Stop : Outcome
  }

  /**
   * Network first, Bluetooth as fallback: every round tries all LAN addresses, and only if none answers,
   * the bonded PC over Bluetooth. While on Bluetooth, the LAN is probed every minute and the link upgrades
   * as soon as it is reachable again.
   */
  private suspend fun loop() {
    val backoff = Backoff()
    while (kotlinx.coroutines.currentCoroutineContext().isActive) {
      _state.value = ConnState.Connecting
      var lastError: String? = null
      var outcome: Outcome? = null

      for (host in candidates()) {
        outcome = attempt(host) { WsSession.connect(PinnedTls.client(identity, pc.fingerprint), WsSession.url(host, pc.port)) }
        if (outcome is Outcome.Error) { lastError = outcome.message; continue }
        break
      }
      if (outcome == null || outcome is Outcome.Error) {
        for (device in BtLink.candidates(context, pc.btAddress)) {
          val o = attempt("Bluetooth") {
            BtLink.connect(device, identity, pc.fingerprint).also { store.update(pc.id) { p -> p.copy(btAddress = device.address) } }
          }
          if (o is Outcome.Error) { lastError = lastError ?: o.message; continue }
          outcome = o
          break
        }
      }

      when (val o = outcome) {
        Outcome.Stop -> return
        is Outcome.Ended -> if (o.hadSession) backoff.reset()
        else -> Unit
      }
      if (upgradeRequested) { upgradeRequested = false; continue } // LAN is back: reconnect right away
      val delay = backoff.next()
      _state.value = ConnState.Waiting(System.currentTimeMillis() + delay, lastError)
      withTimeoutOrNull(delay) { kicks.receive() }?.let { backoff.reset() }
    }
  }

  @Volatile private var upgradeRequested = false

  private suspend fun attempt(label: String, connect: suspend () -> Link): Outcome = try {
    Outcome.Ended(runSession(connect(), label))
  } catch (e: WsSession.ClosedByPeer) {
    when (e.code) {
      CloseCodes.NOT_PAIRED -> {
        Log.w(TAG, "${pc.name}: PC rejected our certificate")
        _state.value = ConnState.NeedsRepair
        Outcome.Stop
      }
      CloseCodes.UNPAIRED -> { onUnpaired(pc.id); Outcome.Stop }
      else -> Outcome.Ended(hadSession = true)
    }
  } catch (e: kotlinx.coroutines.CancellationException) {
    throw e
  } catch (e: Exception) {
    val msg = e.message ?: e.javaClass.simpleName
    Log.i(TAG, "${pc.name} @ $label: $msg")
    Outcome.Error(msg)
  }

  /** Returns true if a session was established (hello exchanged) before it ended normally. */
  private suspend fun runSession(link: Link, address: String): Boolean = kotlinx.coroutines.coroutineScope {
    try {
      link.send(MessageTypes.HELLO, myHello())
      val reply = link.receive(10_000)
      if (reply.type != MessageTypes.HELLO) throw ProtocolException("Expected hello, got ${reply.type}")
      val hello = reply.bodyAs<HelloBody>()

      session = link
      _state.value = ConnState.Connected(address, System.currentTimeMillis(), hello, link.transport)
      if (link.transport == "lan") store.rememberHost(pc.id, address)
      if (hello.name != pc.name) store.update(pc.id) { it.copy(name = hello.name) }
      Log.i(TAG, "Connected to ${hello.name} via ${link.transport} ($address)")
      runCatching { onSession(this@PcConnection) }.onFailure { Log.w(TAG, "onSession failed", it) }

      val probe = if (link.transport == "bluetooth") launch { probeLan(link) } else null
      try {
        while (true) {
          when (val e = link.events.receive()) {
            is WsSession.Event.Message -> {
              if (e.envelope.type == MessageTypes.UNPAIR) throw WsSession.ClosedByPeer(CloseCodes.UNPAIRED, "unpaired")
              runCatching { onMessage(this@PcConnection, e.envelope) }.onFailure { Log.w(TAG, "Handler ${e.envelope.type} failed", it) }
            }
            is WsSession.Event.Binary -> runCatching { onBinary(this@PcConnection, e.data) }.onFailure { Log.w(TAG, "Binary handler failed", it) }
            is WsSession.Event.Closed -> {
              if (e.code >= 4000) throw WsSession.ClosedByPeer(e.code, e.reason)
              return@coroutineScope true
            }
            is WsSession.Event.Failed -> {
              Log.i(TAG, "Session with ${pc.name} failed: ${e.error.message}")
              return@coroutineScope true
            }
          }
        }
        @Suppress("UNREACHABLE_CODE") true
      } finally {
        probe?.cancel()
      }
    } finally {
      if (session === link) session = null
      link.cancel()
    }
  }

  /** While on Bluetooth: every minute, check whether the PC answers on the LAN again; if so, switch. */
  private suspend fun probeLan(link: Link) {
    while (true) {
      kotlinx.coroutines.delay(60_000)
      val client = PinnedTls.client(identity, pc.fingerprint)
      val reachable = candidates().any { host ->
        try {
          WsSession.connect(client, WsSession.url(host, pc.port), 3_000).cancel()
          true
        } catch (e: kotlinx.coroutines.CancellationException) {
          throw e
        } catch (_: Exception) {
          false
        }
      }
      if (reachable) {
        Log.i(TAG, "${pc.name} reachable on the LAN again, leaving Bluetooth")
        upgradeRequested = true
        link.close(1000, "upgrade")
        return
      }
    }
  }
  private fun myHello() = HelloBody(
    deviceId = identity.deviceId,
    name = identity.deviceName,
    platform = "android",
    appVersion = appVersion,
    protocol = ProtocolJson.VERSION,
    capabilities = capabilities(),
  )

  private companion object {
    const val TAG = "WeaveConn"
  }
}
