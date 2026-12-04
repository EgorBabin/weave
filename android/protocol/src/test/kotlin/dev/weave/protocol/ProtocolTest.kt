package dev.weave.protocol

import java.io.File
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.int
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolTest {
  private val vectors: JsonObject =
    Json.parseToJsonElement(File(System.getProperty("weave.vectors"), "pairing.json").readText()).jsonObject

  private fun v(name: String) = vectors[name]!!.jsonPrimitive.content

  @Test
  fun pairingProofsMatchSharedVectors() {
    val secret = v("secret").hexToBytesOrNull()!!
    assertEquals(v("clientProof"), PairingCrypto.clientProof(secret, v("clientFp"), v("hostFp")))
    assertEquals(v("hostProof"), PairingCrypto.hostProof(secret, v("hostFp"), v("clientFp")))
  }

  @Test
  fun verifyRejectsWrongProofs() {
    assertTrue(PairingCrypto.verify(v("clientProof"), v("clientProof").uppercase()))
    assertFalse(PairingCrypto.verify(v("clientProof"), v("hostProof")))
    assertFalse(PairingCrypto.verify(v("clientProof"), "zz"))
  }

  @Test
  fun pairingUriParsesVector() {
    val p = PairingUri.parse(v("qrUri"))
    val e = vectors["qrParsed"]!!.jsonObject
    assertEquals(e["version"]!!.jsonPrimitive.int, p.version)
    assertEquals(e["hostId"]!!.jsonPrimitive.content, p.hostId)
    assertEquals("Living Room PC", p.name)
    assertEquals(listOf("192.168.0.179", "100.101.102.103"), p.hosts)
    assertEquals(47800, p.port)
    assertEquals(v("hostFp"), p.fingerprint)
    assertEquals(16, p.secretBytes.size)
  }

  @Test
  fun pairingWithoutLanAddressesKeepsBluetoothCredentials() {
    val qr = v("qrUri").replace(Regex("&h=[^&]*"), "&h=")
    val pc = PairingUri.parse(qr)
    assertTrue(pc.hosts.isEmpty())
    assertEquals(v("hostFp"), pc.fingerprint)
    assertEquals(v("secret"), pc.secret)
  }

  @Test
  fun pairingUriRejectsGarbage() {
    assertThrows(IllegalArgumentException::class.java) { PairingUri.parse("https://example.com") }
    assertThrows(IllegalArgumentException::class.java) { PairingUri.parse("weave://pair?v=1&id=x") }
  }

  @Test
  fun envelopesParseVectorsIgnoringUnknownFields() {
    for (item in vectors["envelopes"]!!.jsonArray) {
      val o = item.jsonObject
      val env = ProtocolJson.parse(o["json"]!!.jsonPrimitive.content)
      assertEquals(1, env.v)
      assertEquals(o["type"]!!.jsonPrimitive.content, env.type)
      assertEquals(o["id"]!!.jsonPrimitive.content, env.id)
      val replyTo = o["replyTo"]!!.jsonPrimitive
      assertEquals(if (replyTo.isString) replyTo.content else null, env.replyTo)
    }
  }

  @Test
  fun encodeRoundTrip() {
    val hello = HelloBody("d1", "Phone", "android", "0.1.0", 1, listOf("clipboard"))
    val text = ProtocolJson.encode(MessageTypes.HELLO, hello, replyTo = "r1", id = "m1")
    val env = ProtocolJson.parse(text)
    assertEquals("m1", env.id)
    assertEquals("r1", env.replyTo)
    assertEquals(hello, env.bodyAs<HelloBody>())
    assertTrue(text.contains("\"deviceId\":\"d1\""))
  }

  @Test
  fun encodeOmitsNullReplyTo() {
    val env = ProtocolJson.parse(ProtocolJson.encode("x", EmptyBody()))
    assertNull(env.replyTo)
  }

  @Test
  fun binaryFrameMatchesWindowsLayout() {
    // Same vector as the C# BinaryFrame test: textual UUID order, big-endian index.
    val frame = BinaryFrame.encode("00112233-4455-6677-8899-aabbccddeeff", 7, byteArrayOf(9, 8, 7))
    assertEquals(listOf<Byte>(0x01, 0x00, 0x11, 0x22, 0x33), frame.take(5))
    assertEquals(listOf<Byte>(0, 0, 0, 7), frame.slice(17..20))
    val chunk = BinaryFrame.decode(frame)!!
    assertEquals("00112233-4455-6677-8899-aabbccddeeff", chunk.transferId)
    assertEquals(7, chunk.index)
    assertEquals(listOf<Byte>(9, 8, 7), chunk.payload.copyOfRange(chunk.offset, chunk.offset + chunk.length).toList())
  }

  @Test
  fun focusStateOmitsUnknownFields() {
    val text = ProtocolJson.encode(FeatureTypes.FOCUS_STATE, FocusStateBody(dnd = true))
    assertTrue(text.contains("\"dnd\":true"))
    assertFalse(text.contains("silent"))
  }

  @Test
  fun malformedEnvelopesThrow() {
    for (bad in listOf("not json", "[]", "{\"v\":1,\"id\":\"x\"}")) {
      assertThrows(ProtocolException::class.java) { ProtocolJson.parse(bad) }
    }
  }
}
