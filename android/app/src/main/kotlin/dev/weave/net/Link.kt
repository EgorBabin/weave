package dev.weave.net

import dev.weave.protocol.Envelope
import dev.weave.protocol.ProtocolJson
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.withTimeoutOrNull

/**
 * One transport to a PC: WebSocket over TLS on the LAN ([WsSession]) or Bluetooth RFCOMM ([BtLink]).
 * The session code in [PcConnection] and [Pairer] only sees this interface.
 */
interface Link {
  /** "lan" or "bluetooth". */
  val transport: String
  val events: Channel<WsSession.Event>

  fun sendRaw(text: String): Boolean
  fun sendBinary(data: ByteArray): Boolean
  /** Bytes queued but not yet written. Senders of bulk data keep this small. */
  fun queueSize(): Long
  fun close(code: Int = 1000, reason: String = "")
  fun cancel()
}

inline fun <reified T> Link.send(type: String, body: T, replyTo: String? = null): String {
  val id = ProtocolJson.newId()
  if (!sendRaw(ProtocolJson.encode(type, body, replyTo, id))) throw java.io.IOException("Link closed")
  return id
}

/** Waits for the next JSON message, failing on close/error/timeout. Binary frames are skipped. */
suspend fun Link.receive(timeoutMs: Long): Envelope =
  withTimeoutOrNull(timeoutMs) {
    while (true) {
      when (val e = events.receive()) {
        is WsSession.Event.Message -> return@withTimeoutOrNull e.envelope
        is WsSession.Event.Binary -> continue
        is WsSession.Event.Closed -> throw WsSession.ClosedByPeer(e.code, e.reason)
        is WsSession.Event.Failed -> throw e.error
      }
    }
    @Suppress("UNREACHABLE_CODE")
    error("unreachable")
  } ?: throw java.io.IOException("Peer response timed out")
