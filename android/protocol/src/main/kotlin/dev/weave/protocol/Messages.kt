package dev.weave.protocol

import kotlinx.serialization.Serializable

object MessageTypes {
  const val HELLO = "hello"
  const val ERROR = "error"
  const val PAIR_REQUEST = "pair.request"
  const val PAIR_ACCEPT = "pair.accept"
  const val PAIR_REJECT = "pair.reject"
  const val UNPAIR = "device.unpair"
}

object CloseCodes {
  const val NOT_PAIRED = 4001
  const val UNSUPPORTED_VERSION = 4002
  const val REPLACED = 4003
  const val UNPAIRED = 4004
}

const val WEAVE_PATH = "/weave/v1"
const val DEFAULT_PORT = 47800
const val SERVICE_TYPE = "_weave._tcp"

@Serializable
data class HelloBody(
  val deviceId: String,
  val name: String,
  val platform: String,
  val appVersion: String,
  val protocol: Int = ProtocolJson.VERSION,
  val capabilities: List<String> = emptyList(),
)

@Serializable
data class PairRequestBody(
  val deviceId: String,
  val name: String,
  val model: String? = null,
  val platform: String,
  val osVersion: String? = null,
  val appVersion: String,
  val proof: String,
)

@Serializable
data class PairAcceptBody(
  val deviceId: String,
  val name: String,
  val platform: String,
  val appVersion: String,
  val proof: String,
)

@Serializable data class PairRejectBody(val reason: String)

@Serializable data class ErrorBody(val code: String, val message: String? = null)

@Serializable class EmptyBody
