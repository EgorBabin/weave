package dev.weave.protocol

import java.net.URLDecoder
import java.security.MessageDigest
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

object Fingerprint {
  /** SHA-256 of the DER certificate, 64 lowercase hex chars (PROTOCOL.md §2). */
  fun of(der: ByteArray): String = MessageDigest.getInstance("SHA-256").digest(der).toHex()

  fun pretty(fp: String, groups: Int = 4): String = fp.chunked(4).take(groups).joinToString(" ")
}

/** Pairing proofs (PROTOCOL.md §4). */
object PairingCrypto {
  fun clientProof(secret: ByteArray, clientFp: String, hostFp: String): String =
    hmac(secret, "weave-pair-v1|client|$clientFp|$hostFp")

  fun hostProof(secret: ByteArray, hostFp: String, clientFp: String): String =
    hmac(secret, "weave-pair-v1|host|$hostFp|$clientFp")

  fun verify(expectedHex: String, actualHex: String): Boolean {
    val a = expectedHex.hexToBytesOrNull() ?: return false
    val b = actualHex.hexToBytesOrNull() ?: return false
    return MessageDigest.isEqual(a, b)
  }

  private fun hmac(key: ByteArray, data: String): String {
    val mac = Mac.getInstance("HmacSHA256")
    mac.init(SecretKeySpec(key, "HmacSHA256"))
    return mac.doFinal(data.toByteArray(Charsets.UTF_8)).toHex()
  }
}

/** Contents of the pairing QR code. */
data class PairingUri(
  val version: Int,
  val hostId: String,
  val name: String,
  val hosts: List<String>,
  val port: Int,
  val fingerprint: String,
  val secret: String,
) {
  val secretBytes: ByteArray get() = secret.hexToBytesOrNull() ?: error("bad secret")

  companion object {
    private const val PREFIX = "weave://pair?"

    fun parse(uri: String): PairingUri {
      require(uri.startsWith(PREFIX, ignoreCase = true)) { "Not a Weave pairing code" }
      val q = uri.substring(PREFIX.length).split('&').filter { it.isNotEmpty() }.associate {
        val parts = it.split('=', limit = 2)
        parts[0] to URLDecoder.decode(parts.getOrElse(1) { "" }.replace("+", "%2B"), "UTF-8")
      }
      fun req(k: String) = q[k]?.takeIf { it.isNotEmpty() } ?: throw IllegalArgumentException("Missing '$k'")
      val fp = req("fp").lowercase()
      val secret = req("s").lowercase()
      require(fp.length == 64 && fp.hexToBytesOrNull() != null) { "Bad fingerprint" }
      require(secret.hexToBytesOrNull()?.size == 16) { "Bad secret" }
      return PairingUri(
        version = req("v").toInt(),
        hostId = req("id"),
        name = req("n"),
        hosts = requireNotNull(q["h"]) { "Missing 'h'" }.split(',').filter { it.isNotBlank() },
        port = req("p").toInt(),
        fingerprint = fp,
        secret = secret,
      )
    }
  }
}

fun ByteArray.toHex(): String = joinToString("") { "%02x".format(it) }

fun String.hexToBytesOrNull(): ByteArray? {
  if (length % 2 != 0) return null
  return try {
    ByteArray(length / 2) { i -> substring(i * 2, i * 2 + 2).toInt(16).toByte() }
  } catch (_: NumberFormatException) {
    null
  }
}
