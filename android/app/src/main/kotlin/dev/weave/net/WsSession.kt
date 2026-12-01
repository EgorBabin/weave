package dev.weave.net

import dev.weave.protocol.Envelope
import dev.weave.protocol.ProtocolJson
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.withTimeout
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString

/** OkHttp WebSocket callbacks as a coroutine-friendly channel of events. */
class WsSession private constructor() {
  sealed interface Event {
    data class Message(val envelope: Envelope) : Event
    class Binary(val data: ByteArray) : Event
    data class Closed(val code: Int, val reason: String) : Event
    data class Failed(val error: Throwable) : Event
  }

  val events = Channel<Event>(Channel.UNLIMITED)
  private lateinit var socket: WebSocket

  fun sendRaw(text: String): Boolean = socket.send(text)

  fun sendBinary(data: ByteArray): Boolean = socket.send(data.toByteString())

  /** Bytes queued in OkHttp but not yet written; OkHttp fails the socket above 16 MiB. */
  fun queueSize(): Long = socket.queueSize()

  inline fun <reified T> send(type: String, body: T, replyTo: String? = null): String {
    val id = ProtocolJson.newId()
    if (!sendRaw(ProtocolJson.encode(type, body, replyTo, id))) throw java.io.IOException("Socket closed")
    return id
  }

  fun close(code: Int = 1000, reason: String = "") {
    socket.close(code, reason)
  }

  fun cancel() = socket.cancel()

  /** Waits for the next message, failing on close/error/timeout. */
  suspend fun receive(timeoutMs: Long): Envelope =
    when (val e = withTimeout(timeoutMs) { events.receive() }) {
      is Event.Message -> e.envelope
      is Event.Binary -> receive(timeoutMs)
      is Event.Closed -> throw ClosedByPeer(e.code, e.reason)
      is Event.Failed -> throw e.error
    }

  class ClosedByPeer(val code: Int, val reason: String) : Exception("Closed by peer: $code $reason")

  companion object {
    suspend fun connect(client: OkHttpClient, url: String, timeoutMs: Long = 8_000): WsSession {
      val session = WsSession()
      val opened = CompletableDeferred<Unit>()
      val listener = object : WebSocketListener() {
        override fun onOpen(webSocket: WebSocket, response: Response) {
          opened.complete(Unit)
        }

        override fun onMessage(webSocket: WebSocket, text: String) {
          val event = try {
            Event.Message(ProtocolJson.parse(text))
          } catch (e: Exception) {
            Event.Failed(e)
          }
          session.events.trySend(event)
        }

        override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
          session.events.trySend(Event.Binary(bytes.toByteArray()))
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
          webSocket.close(1000, null)
          session.events.trySend(Event.Closed(code, reason))
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
          session.events.trySend(Event.Closed(code, reason))
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
          if (!opened.isCompleted) opened.completeExceptionally(t)
          session.events.trySend(Event.Failed(t))
        }
      }
      session.socket = client.newWebSocket(Request.Builder().url(url).build(), listener)
      try {
        withTimeout(timeoutMs) { opened.await() }
      } catch (e: TimeoutCancellationException) {
        session.socket.cancel()
        throw java.io.IOException("Connection timed out")
      } catch (e: Throwable) {
        session.socket.cancel()
        throw e
      }
      return session
    }

    fun url(host: String, port: Int): String {
      val h = if (host.contains(':') && !host.startsWith("[")) "[$host]" else host
      return "wss://$h:$port${dev.weave.protocol.WEAVE_PATH}"
    }
  }
}
