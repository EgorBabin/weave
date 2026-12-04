package dev.weave.net

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothClass
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothSocket
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.util.Base64
import android.util.Log
import androidx.core.content.ContextCompat
import dev.weave.core.Identity
import dev.weave.protocol.Fingerprint
import dev.weave.protocol.ProtocolJson
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.SecureRandom
import java.security.Signature
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.util.UUID
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * Bluetooth RFCOMM transport (PROTOCOL.md §13), the fallback when the PC is unreachable over IP — for example
 * with Android's "Block connections without VPN", which cuts all non-VPN IP traffic but not Bluetooth.
 * Framing: [kind:1][length:4 BE][payload]; 1 text, 2 binary, 3 close, 4 ping, 5 pong.
 */
class BtLink private constructor(private val socket: BluetoothSocket, val hostFingerprint: String) : Link {
  override val transport = "bluetooth"
  override val events = Channel<WsSession.Event>(Channel.UNLIMITED)

  private val input = DataInputStream(socket.inputStream.buffered(1 shl 16))
  private val output = DataOutputStream(socket.outputStream.buffered(1 shl 16))
  private val queue = LinkedBlockingQueue<Pair<Byte, ByteArray>>()
  private val queued = AtomicLong()
  private val lastReceived = AtomicLong(System.currentTimeMillis())
  private val closed = AtomicBoolean(false)

  private fun start() {
    thread(name = "Weave BT reader", isDaemon = true) { readLoop() }
    thread(name = "Weave BT writer", isDaemon = true) { writeLoop() }
  }

  override fun sendRaw(text: String) = enqueue(KIND_TEXT, text.toByteArray(Charsets.UTF_8))
  override fun sendBinary(data: ByteArray) = enqueue(KIND_BINARY, data)
  override fun queueSize(): Long = queued.get()

  override fun close(code: Int, reason: String) {
    enqueue(KIND_CLOSE, byteArrayOf((code shr 8).toByte(), code.toByte()))
    thread(isDaemon = true) { Thread.sleep(500); cancel() }
  }

  override fun cancel() {
    if (!closed.compareAndSet(false, true)) return
    runCatching { socket.close() }
    queue.offer(KIND_CLOSE to ByteArray(0)) // wake the writer
    events.trySend(WsSession.Event.Closed(1006, "closed"))
  }

  private fun enqueue(kind: Byte, payload: ByteArray): Boolean {
    if (closed.get()) return false
    queued.addAndGet(payload.size.toLong())
    return queue.offer(kind to payload)
  }

  private fun writeLoop() {
    try {
      while (!closed.get()) {
        val item = queue.poll(PING_MS, TimeUnit.MILLISECONDS) ?: (KIND_PING to ByteArray(0))
        if (System.currentTimeMillis() - lastReceived.get() > TIMEOUT_MS) throw IOException("peer silent")
        writeFrame(output, item.first, item.second)
        queued.addAndGet(-item.second.size.toLong())
        if (item.first == KIND_CLOSE) break
      }
    } catch (e: IOException) {
      if (!closed.get()) events.trySend(WsSession.Event.Failed(e))
    } finally {
      cancel()
    }
  }

  private fun readLoop() {
    try {
      while (!closed.get()) {
        val (kind, payload) = readFrame(input) ?: break
        lastReceived.set(System.currentTimeMillis())
        when (kind) {
          KIND_TEXT -> events.trySend(
            runCatching { WsSession.Event.Message(ProtocolJson.parse(payload.toString(Charsets.UTF_8))) }
              .getOrElse { WsSession.Event.Failed(it) },
          )
          KIND_BINARY -> events.trySend(WsSession.Event.Binary(payload))
          KIND_PING -> enqueue(KIND_PONG, ByteArray(0))
          KIND_PONG -> Unit
          KIND_CLOSE -> {
            val code = if (payload.size >= 2) ((payload[0].toInt() and 0xff) shl 8) or (payload[1].toInt() and 0xff) else 1000
            events.trySend(WsSession.Event.Closed(code, "closed by PC"))
            break
          }
        }
      }
    } catch (e: IOException) {
      if (!closed.get()) events.trySend(WsSession.Event.Failed(e))
    } finally {
      cancel()
    }
  }

  companion object {
    private const val TAG = "WeaveBT"
    val SERVICE_UUID: UUID = UUID.fromString("6a1e7c2e-5f0b-4c4e-9f3a-77eaafe5a1b0")
    const val KIND_TEXT: Byte = 1
    const val KIND_BINARY: Byte = 2
    const val KIND_CLOSE: Byte = 3
    const val KIND_PING: Byte = 4
    const val KIND_PONG: Byte = 5
    private const val MAX_FRAME = 16 * 1024 * 1024
    private const val PING_MS = 5_000L
    private const val TIMEOUT_MS = 15_000L

    fun hasPermission(context: Context) = Build.VERSION.SDK_INT < 31 ||
      ContextCompat.checkSelfPermission(context, Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED

    fun adapter(context: Context): BluetoothAdapter? = context.getSystemService(BluetoothManager::class.java)?.adapter

    /** Bonded computers first (the PC paired in Windows Bluetooth settings), then any other bonded device. */
    @SuppressLint("MissingPermission")
    fun candidates(context: Context, preferred: String?): List<BluetoothDevice> {
      val a = adapter(context) ?: return emptyList()
      if (!hasPermission(context)) return emptyList()
      return try {
        if (!a.isEnabled) return emptyList()
        a.bondedDevices.sortedBy {
          when {
            it.address == preferred -> 0
            it.bluetoothClass?.majorDeviceClass == BluetoothClass.Device.Major.COMPUTER -> 1
            else -> 2
          }
        }
      } catch (_: SecurityException) {
        emptyList()
      }
    }

    /**
     * Connects to [device], authenticates both sides, and checks the PC's fingerprint against [expectedHostFp]
     * (the pinned one, or the one from the QR code when pairing). Throws on any mismatch.
     */
    @SuppressLint("MissingPermission")
    suspend fun connect(device: BluetoothDevice, identity: Identity, expectedHostFp: String, timeoutMs: Long = 15_000): BtLink {
      val socket = device.createRfcommSocketToServiceRecord(SERVICE_UUID)
      try {
        withTimeoutOrNull(timeoutMs) {
          suspendCancellableCoroutine<Unit> { cont ->
            thread(isDaemon = true, name = "Weave BT connect") {
              try { socket.connect(); cont.resume(Unit) } catch (e: Exception) { cont.resumeWithException(e) }
            }
            cont.invokeOnCancellation { runCatching { socket.close() } }
          }
        } ?: throw IOException("Bluetooth connection timed out")
        val hostFp = withTimeoutOrNull(timeoutMs) {
          suspendCancellableCoroutine<String> { cont ->
            thread(isDaemon = true, name = "Weave BT auth") {
              try { cont.resume(authenticate(socket.inputStream, socket.outputStream, identity, expectedHostFp)) } catch (e: Exception) { cont.resumeWithException(e) }
            }
            cont.invokeOnCancellation { runCatching { socket.close() } }
          }
        } ?: throw IOException("Bluetooth authentication timed out")
        Log.i(TAG, "Bluetooth link to ${device.address} authenticated")
        return BtLink(socket, hostFp).also { it.start() }
      } catch (e: Throwable) {
        runCatching { socket.close() }
        throw e
      }
    }

    /** Client side of the mutual signature handshake; returns the host certificate fingerprint. */
    private fun authenticate(inp: InputStream, out: OutputStream, identity: Identity, expectedHostFp: String): String {
      val din = DataInputStream(inp)
      val dout = DataOutputStream(out)
      val nonce = ByteArray(32).also { SecureRandom().nextBytes(it) }
      writeJson(dout, mapOf("type" to "bt.hello", "cert" to b64(identity.certificate.encoded), "nonce" to b64(nonce)))
      val reply = readJson(din)
      val hostCert = CertificateFactory.getInstance("X.509")
        .generateCertificate(unb64(reply.str("cert")).inputStream()) as X509Certificate
      val hostFp = Fingerprint.of(hostCert.encoded)
      if (hostFp != expectedHostFp) throw IOException("Unexpected PC certificate")
      val verifier = Signature.getInstance("SHA256withECDSA").apply {
        initVerify(hostCert.publicKey)
        update("weave-bt-v1|host|".toByteArray() + nonce)
      }
      if (!verifier.verify(unb64(reply.str("sig")))) throw IOException("bad PC signature")
      val signer = Signature.getInstance("SHA256withECDSA").apply {
        initSign(identity.privateKey)
        update("weave-bt-v1|client|".toByteArray() + unb64(reply.str("nonce")))
      }
      writeJson(dout, mapOf("type" to "bt.proof", "sig" to b64(signer.sign())))
      return hostFp
    }

    private fun writeJson(out: DataOutputStream, map: Map<String, String>) =
      writeFrame(out, KIND_TEXT, JsonObject(map.mapValues { JsonPrimitive(it.value) }).toString().toByteArray())

    private fun readJson(inp: DataInputStream): JsonObject {
      val (kind, payload) = readFrame(inp) ?: throw IOException("closed during auth")
      if (kind != KIND_TEXT) throw IOException("expected text frame")
      return ProtocolJson.json.parseToJsonElement(payload.toString(Charsets.UTF_8)).jsonObject
    }

    private fun JsonObject.str(k: String) = this[k]?.jsonPrimitive?.content ?: throw IOException("missing $k")
    private fun b64(b: ByteArray) = Base64.encodeToString(b, Base64.NO_WRAP)
    private fun unb64(s: String) = Base64.decode(s, Base64.DEFAULT)

    private fun writeFrame(out: DataOutputStream, kind: Byte, payload: ByteArray) {
      synchronized(out) {
        out.writeByte(kind.toInt())
        out.writeInt(payload.size)
        out.write(payload)
        out.flush()
      }
    }

    private fun readFrame(inp: DataInputStream): Pair<Byte, ByteArray>? {
      val kind = inp.read()
      if (kind < 0) return null
      val len = inp.readInt()
      if (len < 0 || len > MAX_FRAME) throw IOException("bad frame length $len")
      val payload = ByteArray(len)
      inp.readFully(payload)
      return kind.toByte() to payload
    }
  }
}
