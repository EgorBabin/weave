package dev.weave.net

import android.content.Context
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

/**
 * One-time QR pairing (PROTOCOL.md §4). Tries the LAN addresses from the QR code first, then — if the PC
 * can't be reached over IP — every bonded computer over Bluetooth, accepting only the one whose certificate
 * matches the QR fingerprint.
 */
class Pairer(
  private val context: Context,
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
      } catch (e: kotlinx.coroutines.CancellationException) {
        throw e
      } catch (e: Exception) {
        lastError = e
        continue
      }
      return pairOver(ws, uri, host = host, btAddress = null)
    }
    for (device in BtLink.candidates(context, preferred = null)) {
      val link = try {
        BtLink.connect(device, identity, uri.fingerprint)
      } catch (e: kotlinx.coroutines.CancellationException) {
        throw e
      } catch (e: Exception) {
        lastError = e
        continue
      }
      return pairOver(link, uri, host = null, btAddress = device.address)
    }
    throw Failure.Unreachable(uri.hosts + "Bluetooth", lastError)
  }

  private suspend fun pairOver(link: Link, uri: PairingUri, host: String?, btAddress: String?): PairedPc {
    try {
      val proof = PairingCrypto.clientProof(uri.secretBytes, identity.fingerprint, uri.fingerprint)
      link.send(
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
      val reply = link.receive(20_000)
      when (reply.type) {
        MessageTypes.PAIR_ACCEPT -> {
          val body = reply.bodyAs<PairAcceptBody>()
          val expected = PairingCrypto.hostProof(uri.secretBytes, uri.fingerprint, identity.fingerprint)
          if (!PairingCrypto.verify(expected, body.proof)) throw Failure.BadHostProof()
          val pc = PairedPc(
            id = body.deviceId,
            name = body.name,
            fingerprint = uri.fingerprint,
            hosts = (listOfNotNull(host) + uri.hosts).distinct(),
            port = uri.port,
            btAddress = btAddress,
          )
          store.upsert(pc)
          return pc
        }
        MessageTypes.PAIR_REJECT -> throw Failure.Rejected(reply.bodyAs<PairRejectBody>().reason)
        else -> throw Failure.Rejected("unexpected ${reply.type}")
      }
    } finally {
      link.close(1000, "paired")
    }
  }
}
