package dev.weave.feature

import dev.weave.net.ConnectionManager
import dev.weave.net.PcConnection
import dev.weave.protocol.Capabilities
import dev.weave.protocol.EmptyBody
import dev.weave.protocol.FeatureTypes
import dev.weave.protocol.MonitorInfo
import dev.weave.protocol.PowerActionBody
import dev.weave.protocol.PowerTimerSetBody
import dev.weave.protocol.PowerTimerStateBody
import dev.weave.protocol.ProtocolJson
import dev.weave.protocol.ScreenCaptureBody
import dev.weave.protocol.ScreenMonitorsBody
import dev.weave.protocol.bodyAs
import java.io.File
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeout

data class PcTimer(val action: String, val at: Long)

/** Power, shutdown timer and PC screenshots (PROTOCOL.md §9–10). */
class PcControl(private val connections: ConnectionManager, private val files: FileFeature) {
  private val _timers = MutableStateFlow<Map<String, PcTimer>>(emptyMap())
  private val pending = ConcurrentHashMap<String, CompletableDeferred<ScreenMonitorsBody>>()

  /** Active timer per PC id. */
  val timers: StateFlow<Map<String, PcTimer>> = _timers.asStateFlow()

  init {
    connections.addCapability(Capabilities.POWER)
    connections.addCapability(Capabilities.SCREEN)
    connections.registerHandler(FeatureTypes.POWER_TIMER_STATE) { conn, env ->
      val s = env.bodyAs<PowerTimerStateBody>()
      val action = s.action
      val at = s.at
      _timers.value = if (action != null && at != null) _timers.value + (conn.pc.id to PcTimer(action, at))
      else _timers.value - conn.pc.id
    }
    connections.registerHandler(FeatureTypes.SCREEN_MONITORS) { _, env ->
      env.replyTo?.let { pending.remove(it)?.complete(env.bodyAs()) }
    }
  }

  fun power(conn: PcConnection, action: String) = conn.send(FeatureTypes.POWER_ACTION, PowerActionBody(action))

  fun setTimer(conn: PcConnection, action: String, at: Long) = conn.send(FeatureTypes.POWER_TIMER_SET, PowerTimerSetBody(action, at))

  fun cancelTimer(conn: PcConnection) = conn.send(FeatureTypes.POWER_TIMER_CANCEL, EmptyBody())

  suspend fun monitors(conn: PcConnection): List<MonitorInfo> {
    val id = ProtocolJson.newId()
    val reply = CompletableDeferred<ScreenMonitorsBody>()
    pending[id] = reply
    try {
      if (!conn.sendRaw(ProtocolJson.encode(FeatureTypes.SCREEN_MONITORS, EmptyBody(), id = id))) throw IOException("not connected")
      return withTimeout(10_000) { reply.await() }.monitors.orEmpty()
    } finally {
      pending.remove(id)
    }
  }

  /** Requests a screenshot and waits for the PNG to arrive (it streams as a file transfer). */
  suspend fun screenshot(conn: PcConnection, monitor: String): File = coroutineScope {
    val id = ProtocolJson.newId()
    // Subscribe before asking, so a fast reply can't slip past us.
    val arrival = async(start = CoroutineStart.UNDISPATCHED) { files.screenshots.first { it.first == id }.second }
    if (!conn.sendRaw(ProtocolJson.encode(FeatureTypes.SCREEN_CAPTURE, ScreenCaptureBody(monitor), id = id))) {
      arrival.cancel()
      throw IOException("not connected")
    }
    withTimeout(60_000) { arrival.await() }
  }
}
