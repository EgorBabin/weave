package dev.weave.core

import android.content.Context
import java.io.File
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json

@Serializable
data class PairedPc(
  val id: String,
  val name: String,
  val fingerprint: String,
  /** Addresses from the QR code / last successful connections, most recent first. */
  val hosts: List<String>,
  val port: Int,
  /** User-entered address (for example a Tailscale IP); tried first when set. */
  val manualHost: String? = null,
  /** Bluetooth address of this PC once a Bluetooth link has been authenticated (fallback transport). */
  val btAddress: String? = null,
  val pairedAt: Long = System.currentTimeMillis(),
)

/** Paired PCs persisted as JSON in app-private storage. */
class PairedPcStore(context: Context) {
  private val file = File(context.filesDir, "paired_pcs.json")
  private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
  private val serializer = ListSerializer(PairedPc.serializer())
  private val _pcs = MutableStateFlow(load())

  val pcs: StateFlow<List<PairedPc>> = _pcs.asStateFlow()

  fun upsert(pc: PairedPc) = mutate { list -> list.filterNot { it.id == pc.id } + pc }

  fun remove(id: String) = mutate { list -> list.filterNot { it.id == id } }

  fun update(id: String, transform: (PairedPc) -> PairedPc) = mutate { list ->
    list.map { if (it.id == id) transform(it) else it }
  }

  /** Remembers an address that worked, keeping at most 4. */
  fun rememberHost(id: String, host: String) = update(id) { pc ->
    if (pc.hosts.firstOrNull() == host) pc else pc.copy(hosts = (listOf(host) + pc.hosts).distinct().take(4))
  }

  @Synchronized
  private fun mutate(block: (List<PairedPc>) -> List<PairedPc>) {
    _pcs.update(block)
    val tmp = File(file.parentFile, file.name + ".tmp")
    tmp.writeText(json.encodeToString(serializer, _pcs.value))
    tmp.renameTo(file)
  }

  private fun load(): List<PairedPc> =
    runCatching { json.decodeFromString(serializer, file.readText()) }.getOrDefault(emptyList())
}
