package dev.weave.net

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.util.Log
import dev.weave.protocol.SERVICE_TYPE
import java.net.Inet4Address
import java.util.concurrent.Executors
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update

/** A Weave PC seen on the local network via mDNS. */
data class DiscoveredHost(val hostId: String, val name: String, val address: String, val port: Int)

/**
 * mDNS/DNS-SD discovery of `_weave._tcp` through NsdManager.
 * Results are keyed by the host id from the TXT record, so a PC is found even after its IP changes.
 */
class Discovery(context: Context) {
  private val nsd = context.getSystemService(NsdManager::class.java)
  private val executor = Executors.newSingleThreadExecutor()
  private val _hosts = MutableStateFlow<Map<String, DiscoveredHost>>(emptyMap())
  private val resolveQueue = ArrayDeque<NsdServiceInfo>()
  private var resolving = false
  private var listener: NsdManager.DiscoveryListener? = null
  private val infoCallbacks = mutableMapOf<String, NsdManager.ServiceInfoCallback>()

  val hosts: StateFlow<Map<String, DiscoveredHost>> = _hosts.asStateFlow()

  @Synchronized
  fun start() {
    if (listener != null) return
    val l = object : NsdManager.DiscoveryListener {
      override fun onDiscoveryStarted(serviceType: String) { Log.i(TAG, "Discovery started") }
      override fun onDiscoveryStopped(serviceType: String) { Log.i(TAG, "Discovery stopped") }
      override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
        Log.w(TAG, "Start discovery failed: $errorCode")
        synchronized(this@Discovery) { listener = null }
      }
      override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) { Log.w(TAG, "Stop failed: $errorCode") }
      override fun onServiceFound(info: NsdServiceInfo) = resolve(info)
      override fun onServiceLost(info: NsdServiceInfo) {
        _hosts.update { m -> m.filterValues { it.name != info.serviceName } }
        if (Build.VERSION.SDK_INT >= 34) synchronized(this@Discovery) {
          infoCallbacks.remove(info.serviceName)?.let { runCatching { nsd.unregisterServiceInfoCallback(it) } }
        }
      }
    }
    listener = l
    runCatching { nsd.discoverServices(SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, l) }
      .onFailure { Log.w(TAG, "discoverServices failed", it); listener = null }
  }

  @Synchronized
  fun stop() {
    listener?.let { runCatching { nsd.stopServiceDiscovery(it) } }
    listener = null
    if (Build.VERSION.SDK_INT >= 34) {
      infoCallbacks.values.forEach { runCatching { nsd.unregisterServiceInfoCallback(it) } }
    }
    infoCallbacks.clear()
    resolveQueue.clear()
    resolving = false
  }

  private fun resolve(info: NsdServiceInfo) {
    if (Build.VERSION.SDK_INT >= 34) {
      synchronized(this) {
        if (infoCallbacks.containsKey(info.serviceName)) return
        val cb = object : NsdManager.ServiceInfoCallback {
          override fun onServiceInfoCallbackRegistrationFailed(errorCode: Int) {
            Log.w(TAG, "Info callback failed: $errorCode")
          }
          override fun onServiceUpdated(si: NsdServiceInfo) = publish(si, si.hostAddresses.map { it })
          override fun onServiceLost() = Unit
          override fun onServiceInfoCallbackUnregistered() = Unit
        }
        infoCallbacks[info.serviceName] = cb
        runCatching { nsd.registerServiceInfoCallback(info, executor, cb) }
          .onFailure { Log.w(TAG, "registerServiceInfoCallback failed", it) }
      }
    } else {
      synchronized(this) { resolveQueue.addLast(info) }
      resolveNextLegacy()
    }
  }

  @Suppress("DEPRECATION")
  private fun resolveNextLegacy() {
    val next = synchronized(this) {
      if (resolving) return
      resolveQueue.removeFirstOrNull()?.also { resolving = true }
    } ?: return
    nsd.resolveService(next, object : NsdManager.ResolveListener {
      override fun onResolveFailed(si: NsdServiceInfo, errorCode: Int) = done()
      override fun onServiceResolved(si: NsdServiceInfo) {
        publish(si, listOfNotNull(si.host))
        done()
      }

      private fun done() {
        synchronized(this@Discovery) { resolving = false }
        resolveNextLegacy()
      }
    })
  }

  private fun publish(si: NsdServiceInfo, addresses: List<java.net.InetAddress>) {
    val id = si.attributes["id"]?.toString(Charsets.UTF_8) ?: return
    // Prefer IPv4: the PC advertises an IPv4 address and Kestrel listens dual-stack.
    val addr = (addresses.firstOrNull { it is Inet4Address } ?: addresses.firstOrNull())?.hostAddress ?: return
    val host = DiscoveredHost(id, si.serviceName, addr, si.port)
    Log.i(TAG, "Found ${host.name} at ${host.address}:${host.port}")
    _hosts.update { it + (id to host) }
  }

  private companion object {
    const val TAG = "WeaveDiscovery"
  }
}
