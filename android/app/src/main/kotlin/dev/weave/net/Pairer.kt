package dev.weave.net

import android.os.Build
import dev.weave.core.Identity
import dev.weave.core.PairedPc
import dev.weave.core.PairedPcStore
import dev.weave.protocol.MessageTypes
import dev.weave.protocol.PairAcceptBody
import dev.weave.protocol.PairRejectBody
import dev.weave.protocol.PairRequestBody
import dev.weave.protocol.PairingCrypto
import dev.weave.protocol.PairingUri
import dev.weave.protocol.bodyAs

/** One-time QR pairing (PROTOCOL.md §4). */
class Pairer(
  private val identity: Identity,
  private val store: PairedPcStore,
  private val appVersion: String,
) {
  sealed class Failure(message: String) : Exception(message) {
    class Unreachable(val tried: List<String>, cause: Throwable?) : Failure("Unreachable: ${tried.joinToString()}") {
      init { cause?.let { initCause(it) } }
    }
    class Rejected(val reason: String) : Failure("Rejected: $reason")
    class BadHostProof : Failure("PC failed to prove it saw the same QR code")
  }

  suspend fun pair(uri: PairingUri): PairedPc {
    val client = PinnedTls.client(identity, uri.fingerprint)
    var lastError: Throwable? = null
    for (host in uri.hosts) {
      val ws = try {
        WsSession.connect(client, WsSession.url(host, uri.port))
      } catch (e: Exception) {
        lastError = e
        continue
      }
      try {
        val proof = PairingCrypto.clientProof(uri.secretBytes, identity.fingerprint, uri.fingerprint)
        ws.send(
          MessageTypes.PAIR_REQUEST,
          PairRequestBody(
            deviceId = identity.deviceId,
            name = identity.deviceName,
            model = identity.model,
            platform = "android",
            osVersion = Build.VERSION.RELEASE,
            appVersion = appVersion,
            proof = proof,
          ),
        )
        val reply = ws.receive(15_000)
        when (reply.type) {
          MessageTypes.PAIR_ACCEPT -> {
            val body = reply.bodyAs<PairAcceptBody>()
            val expected = PairingCrypto.hostProof(uri.secretBytes, uri.fingerprint, identity.fingerprint)
            if (!PairingCrypto.verify(expected, body.proof)) throw Failure.BadHostProof()
            val pc = PairedPc(
              id = body.deviceId,
              name = body.name,
              fingerprint = uri.fingerprint,
              hosts = (listOf(host) + uri.hosts).distinct(),
              port = uri.port,
            )
            store.upsert(pc)
            return pc
          }
          MessageTypes.PAIR_REJECT -> throw Failure.Rejected(reply.bodyAs<PairRejectBody>().reason)
          else -> throw Failure.Rejected("unexpected ${reply.type}")
        }
      } finally {
        ws.close(1000, "paired")
      }
    }
    throw Failure.Unreachable(uri.hosts, lastError)
  }
}
