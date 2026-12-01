package dev.weave.protocol

import java.nio.ByteBuffer
import java.util.UUID
import kotlinx.serialization.Serializable

object PhoneTypes {
  const val CAP_PHONE = "phone"
  const val CAP_REMOTE = "remote"
  const val BATTERY_STATE = "battery.state"
  const val RING = "phone.ring"
  const val LINK_OPEN = "link.open"
  const val REMOTE_TARGETS = "remote.targets"
  const val REMOTE_START = "remote.start"
  const val REMOTE_STARTED = "remote.started"
  const val REMOTE_ACK = "remote.ack"
  const val REMOTE_INPUT = "remote.input"
  const val REMOTE_STOP = "remote.stop"
}

@Serializable data class BatteryStateBody(val level: Int, val charging: Boolean)
@Serializable data class RingBody(val ring: Boolean)
@Serializable data class LinkOpenBody(val url: String, val text: String? = null)

@Serializable data class WindowInfo(val id: String, val title: String, val app: String)
@Serializable data class RemoteTargetsBody(val monitors: List<MonitorInfo>? = null, val windows: List<WindowInfo>? = null)
@Serializable data class RemoteStartBody(val target: String, val maxWidth: Int = 1600, val quality: Int = 60)
@Serializable data class RemoteStartedBody(val streamId: String, val width: Int, val height: Int, val control: Boolean)
@Serializable data class RemoteAckBody(val streamId: String, val seq: Long)
@Serializable
data class RemoteInputBody(
  val streamId: String,
  val kind: String,
  val x: Double = 0.0,
  val y: Double = 0.0,
  val dy: Int = 0,
  val text: String? = null,
  val key: String? = null,
)
@Serializable data class RemoteStopBody(val streamId: String)

/** Remote frame (PROTOCOL.md §12): [0x02][streamId 16][seq uint32][JPEG]. */
object RemoteFrame {
  const val KIND: Byte = 0x02
  const val HEADER_SIZE = 21

  class Frame(val streamId: String, val seq: Long, val data: ByteArray, val offset: Int, val length: Int)

  fun decode(frame: ByteArray): Frame? {
    if (frame.size < HEADER_SIZE || frame[0] != KIND) return null
    val buf = ByteBuffer.wrap(frame)
    buf.get()
    val id = UUID(buf.long, buf.long).toString()
    val seq = buf.int.toLong() and 0xffffffffL
    return Frame(id, seq, frame, HEADER_SIZE, frame.size - HEADER_SIZE)
  }
}
