package dev.weave.feature

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import dev.weave.net.ConnectionManager
import dev.weave.net.PcConnection
import dev.weave.protocol.PhoneTypes
import dev.weave.protocol.RemoteAckBody
import dev.weave.protocol.RemoteFrame
import dev.weave.protocol.RemoteInputBody
import dev.weave.protocol.RemoteStartBody
import dev.weave.protocol.RemoteStartedBody
import dev.weave.protocol.RemoteStopBody
import dev.weave.protocol.RemoteTargetsBody
import dev.weave.protocol.bodyAs
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** Phone side of the remote screen (PROTOCOL.md §12): picks a target, shows frames, sends input. */
class RemoteFeature(private val connections: ConnectionManager) {
  data class Session(val conn: PcConnection, val started: RemoteStartedBody)

  private val _frame = MutableStateFlow<Bitmap?>(null)
  private val _session = MutableStateFlow<Session?>(null)

  val frame: StateFlow<Bitmap?> = _frame.asStateFlow()
  val session: StateFlow<Session?> = _session.asStateFlow()

  init {
    connections.addCapability(PhoneTypes.CAP_REMOTE)
    connections.registerBinary(RemoteFrame.KIND) { conn, data -> onFrame(conn, data) }
    connections.registerHandler(PhoneTypes.REMOTE_STOP) { _, env ->
      if (_session.value?.started?.streamId == env.bodyAs<RemoteStopBody>().streamId) _session.value = null
    }
  }

  suspend fun targets(conn: PcConnection): RemoteTargetsBody =
    connections.request(conn, PhoneTypes.REMOTE_TARGETS, dev.weave.protocol.EmptyBody()).bodyAs()

  /** Starts a stream. The PC may show a consent dialog first, so allow plenty of time. */
  suspend fun start(conn: PcConnection, target: String, maxWidth: Int): RemoteStartedBody {
    stop()
    _frame.value = null
    // Bluetooth carries ~200 KB/s: smaller, softer frames keep the picture moving.
    val bt = (conn.state.value as? dev.weave.net.ConnState.Connected)?.transport == "bluetooth"
    val request = if (bt) RemoteStartBody(target, minOf(maxWidth, 900), 40) else RemoteStartBody(target, maxWidth, 60)
    val started = connections.request(conn, PhoneTypes.REMOTE_START, request, timeoutMs = 90_000)
      .bodyAs<RemoteStartedBody>()
    _session.value = Session(conn, started)
    return started
  }

  fun stop() {
    _session.value?.let { it.conn.send(PhoneTypes.REMOTE_STOP, RemoteStopBody(it.started.streamId)) }
    _session.value = null
  }

  fun input(kind: String, x: Double = 0.0, y: Double = 0.0, dy: Int = 0, text: String? = null, key: String? = null) {
    val s = _session.value ?: return
    if (!s.started.control) return
    s.conn.send(PhoneTypes.REMOTE_INPUT, RemoteInputBody(s.started.streamId, kind, x, y, dy, text, key))
  }

  private fun onFrame(conn: PcConnection, data: ByteArray) {
    val f = RemoteFrame.decode(data) ?: return
    val s = _session.value ?: return
    if (s.started.streamId != f.streamId) return
    BitmapFactory.decodeByteArray(f.data, f.offset, f.length)?.let { _frame.value = it }
    // Acknowledge after decoding: the PC sends the next frame only when we keep up.
    conn.send(PhoneTypes.REMOTE_ACK, RemoteAckBody(f.streamId, f.seq))
  }
}
