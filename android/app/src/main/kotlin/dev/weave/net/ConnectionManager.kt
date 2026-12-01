package dev.weave.net

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.util.Log
import dev.weave.core.Identity
import dev.weave.core.PairedPc
import dev.weave.core.PairedPcStore
import dev.weave.protocol.EmptyBody
import dev.weave.protocol.Envelope
import dev.weave.protocol.MessageTypes
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArraySet
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

data class PcStatus(val pc: PairedPc, val state: ConnState)

typealias MessageHandler = suspend (PcConnection, Envelope) -> Unit

/**
 * Owns one [PcConnection] per paired PC, wires discovery and network changes to reconnects,
 * and routes incoming messages to feature handlers.
 */
class ConnectionManager(
  context: Context,
  private val identity: Identity,
  private val store: PairedPcStore,
  private val discovery: Discovery,
  private val appVersion: String,
) {
  private val connectivity = context.getSystemService(ConnectivityManager::class.java)
  private val connections = ConcurrentHashMap<String, PcConnection>()
  private val handlers = ConcurrentHashMap<String, MessageHandler>()
  private val capabilities = CopyOnWriteArraySet<String>()
  private val _statuses = MutableStateFlow<List<PcStatus>>(emptyList())
  private val jobs = mutableListOf<Job>()
  private var scope: CoroutineScope? = null
  private var networkCallback: ConnectivityManager.NetworkCallback? = null

  val statuses: StateFlow<List<PcStatus>> = _statuses.asStateFlow()

  fun addCapability(name: String) = capabilities.add(name)

  fun registerHandler(type: String, handler: MessageHandler) {
    handlers[type] = handler
  }

  /** Binary frames (file chunks). */
  var binaryHandler: (suspend (PcConnection, ByteArray) -> Unit)? = null

  private val sessionListeners = CopyOnWriteArraySet<(PcConnection) -> Unit>()

  /** Called after each successful hello, e.g. to send initial feature state. */
  fun onSessionStarted(listener: (PcConnection) -> Unit) = sessionListeners.add(listener)

  /** The PC to act on from the UI: the user's primary PC if connected, else any connected one. */
  fun target(primaryId: String?): PcConnection? =
    connections[primaryId]?.takeIf { it.isConnected } ?: connected.firstOrNull()

  fun connection(pcId: String): PcConnection? = connections[pcId]

  val connected: List<PcConnection> get() = connections.values.filter { it.isConnected }

  inline fun <reified T> broadcast(type: String, body: T) {
    connected.forEach { it.send(type, body) }
  }

  @Synchronized
  fun start(scope: CoroutineScope) {
    if (this.scope != null) return
    this.scope = scope
    discovery.start()
    jobs += scope.launch { store.pcs.collect { sync(it) } }
    jobs += scope.launch {
      // A PC appeared or moved on the LAN: retry immediately instead of waiting out the backoff.
      discovery.hosts.collect { hosts ->
        hosts.keys.forEach { id -> connections[id]?.takeUnless { it.isConnected }?.kick() }
      }
    }
    registerNetworkCallback()
  }

  @Synchronized
  fun stop() {
    jobs.forEach { it.cancel() }
    jobs.clear()
    networkCallback?.let { runCatching { connectivity.unregisterNetworkCallback(it) } }
    networkCallback = null
    discovery.stop()
    connections.values.forEach { it.stop() }
    connections.clear()
    scope = null
    publish()
  }

  fun kickAll() = connections.values.forEach { it.kick() }

  /** Removes the PC here and tells it to forget us too (if connected). */
  fun unpair(pcId: String) {
    connections[pcId]?.send(MessageTypes.UNPAIR, EmptyBody())
    store.remove(pcId)
  }

  private fun sync(pcs: List<PairedPc>) {
    val scope = scope ?: return
    val ids = pcs.map { it.id }.toSet()
    connections.keys.filterNot { it in ids }.forEach { id -> connections.remove(id)?.stop() }
    for (pc in pcs) {
      val existing = connections[pc.id]
      if (existing == null) {
        val conn = PcConnection(
          pc, identity, store, discovery, appVersion, { capabilities.toList() }, ::dispatch,
          onBinary = { c, data -> binaryHandler?.invoke(c, data) },
          onSession = { c -> sessionListeners.forEach { l -> runCatching { l(c) } } },
          onUnpaired = { id -> Log.i(TAG, "PC $id unpaired us"); store.remove(id) },
        )
        connections[pc.id] = conn
        scope.launch { conn.state.collect { publish() } }
        conn.start(scope)
      } else {
        val manualChanged = existing.pc.manualHost != pc.manualHost
        existing.pc = pc
        if (manualChanged) existing.kick()
      }
    }
    publish()
  }

  private suspend fun dispatch(conn: PcConnection, env: Envelope) {
    handlers[env.type]?.invoke(conn, env) // unknown types are ignored (PROTOCOL.md §3)
  }

  private fun publish() {
    val pcs = store.pcs.value
    _statuses.value = pcs.map { pc -> PcStatus(pc, connections[pc.id]?.state?.value ?: ConnState.Idle) }
  }

  private fun registerNetworkCallback() {
    val request = NetworkRequest.Builder()
      .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
      .build()
    val cb = object : ConnectivityManager.NetworkCallback() {
      override fun onAvailable(network: Network) {
        Log.i(TAG, "Network available, reconnecting")
        kickAll()
      }
    }
    runCatching { connectivity.registerNetworkCallback(request, cb) }.onSuccess { networkCallback = cb }
  }

  private companion object {
    const val TAG = "WeaveConnMgr"
  }
}
