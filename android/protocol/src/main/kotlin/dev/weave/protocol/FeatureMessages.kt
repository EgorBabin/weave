package dev.weave.protocol

import java.nio.ByteBuffer
import java.util.UUID
import kotlinx.serialization.Serializable

object Capabilities {
  const val CLIPBOARD = "clipboard"
  const val FOCUS = "focus"
  const val POWER = "power"
  const val FILES = "files"
  const val SCREEN = "screen"
}

object FeatureTypes {
  const val CLIPBOARD_SET = "clipboard.set"
  const val FOCUS_STATE = "focus.state"
  const val POWER_ACTION = "power.action"
  const val POWER_TIMER_SET = "power.timer.set"
  const val POWER_TIMER_CANCEL = "power.timer.cancel"
  const val POWER_TIMER_STATE = "power.timer.state"
  const val SCREEN_MONITORS = "screen.monitors"
  const val SCREEN_CAPTURE = "screen.capture"
  const val FILE_OFFER = "file.offer"
  const val FILE_ACCEPT = "file.accept"
  const val FILE_REJECT = "file.reject"
  const val FILE_END = "file.end"
  const val FILE_DONE = "file.done"
  const val FILE_CANCEL = "file.cancel"
  const val FILE_PROGRESS = "file.progress"
}

@Serializable
data class ClipboardSetBody(
  val kind: String,
  val text: String? = null,
  val mime: String? = null,
  val data: String? = null,
  val hash: String,
  val sensitive: Boolean = false,
)

@Serializable data class FocusStateBody(val dnd: Boolean? = null, val silent: Boolean? = null)

@Serializable data class PowerActionBody(val action: String)
@Serializable data class PowerTimerSetBody(val action: String, val at: Long)
@Serializable data class PowerTimerStateBody(val action: String? = null, val at: Long? = null)

@Serializable data class MonitorInfo(val id: String, val name: String, val primary: Boolean, val width: Int, val height: Int)
@Serializable data class ScreenMonitorsBody(val monitors: List<MonitorInfo>? = null)
@Serializable data class ScreenCaptureBody(val monitor: String)

@Serializable data class FileMeta(val name: String, val size: Long, val mime: String? = null)
@Serializable data class FileOfferBody(val transferId: String, val files: List<FileMeta>, val purpose: String = "files")
@Serializable data class FileTransferRef(val transferId: String)
@Serializable data class FileRejectBody(val transferId: String, val reason: String? = null)
@Serializable data class FileEndBody(val transferId: String, val index: Int, val sha256: String)
@Serializable data class FileDoneBody(val transferId: String, val ok: Boolean, val reason: String? = null)
@Serializable data class FileCancelBody(val transferId: String, val reason: String? = null)
@Serializable data class FileProgressBody(val transferId: String, val bytes: Long)

/** Binary frame codec (PROTOCOL.md §6). */
object BinaryFrame {
  const val KIND_FILE_CHUNK: Byte = 0x01
  const val HEADER_SIZE = 21
  const val MAX_PAYLOAD = 256 * 1024

  data class Chunk(val transferId: String, val index: Int, val payload: ByteArray, val offset: Int, val length: Int)

  fun encode(transferId: String, index: Int, payload: ByteArray, offset: Int = 0, length: Int = payload.size): ByteArray {
    val uuid = UUID.fromString(transferId)
    return ByteBuffer.allocate(HEADER_SIZE + length)
      .put(KIND_FILE_CHUNK)
      .putLong(uuid.mostSignificantBits) // big-endian = textual order
      .putLong(uuid.leastSignificantBits)
      .putInt(index)
      .put(payload, offset, length)
      .array()
  }

  fun decode(frame: ByteArray): Chunk? {
    if (frame.size < HEADER_SIZE || frame[0] != KIND_FILE_CHUNK) return null
    val buf = ByteBuffer.wrap(frame)
    buf.get()
    val id = UUID(buf.long, buf.long).toString()
    val index = buf.int
    return Chunk(id, index, frame, HEADER_SIZE, frame.size - HEADER_SIZE)
  }
}
