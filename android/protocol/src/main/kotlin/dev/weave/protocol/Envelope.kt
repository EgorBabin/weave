package dev.weave.protocol

import java.util.UUID
import kotlinx.serialization.SerializationException
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.encodeToJsonElement
import kotlinx.serialization.json.jsonObject

/** A protocol message (PROTOCOL.md §3). */
@Serializable
data class Envelope(
  val v: Int,
  val type: String,
  val id: String,
  val replyTo: String? = null,
  val body: JsonObject = JsonObject(emptyMap()),
)

class ProtocolException(message: String) : Exception(message)

object ProtocolJson {
  const val VERSION = 1

  val json = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
    encodeDefaults = true
  }

  fun newId(): String = UUID.randomUUID().toString()

  fun parse(text: String): Envelope =
    try {
      json.decodeFromString(Envelope.serializer(), text)
    } catch (e: SerializationException) {
      throw ProtocolException("Malformed envelope: ${e.message}")
    } catch (e: IllegalArgumentException) {
      throw ProtocolException("Malformed envelope: ${e.message}")
    }

  inline fun <reified T> encode(type: String, body: T, replyTo: String? = null, id: String = newId()): String {
    val bodyJson = json.encodeToJsonElement(body).jsonObject
    return json.encodeToString(Envelope.serializer(), Envelope(VERSION, type, id, replyTo, bodyJson))
  }

  inline fun <reified T> decodeBody(envelope: Envelope): T =
    try {
      json.decodeFromJsonElement<T>(envelope.body)
    } catch (e: SerializationException) {
      throw ProtocolException("Bad body for '${envelope.type}': ${e.message}")
    }
}

inline fun <reified T> Envelope.bodyAs(): T = ProtocolJson.decodeBody(this)
