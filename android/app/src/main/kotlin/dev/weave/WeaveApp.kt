package dev.weave

import android.app.Activity
import android.app.Application
import android.content.Context
import android.os.Bundle
import dev.weave.core.FreezeWatch
import dev.weave.core.Identity
import dev.weave.core.PairedPcStore
import dev.weave.feature.ClipboardFeature
import dev.weave.feature.FileFeature
import dev.weave.feature.FocusFeature
import dev.weave.feature.PcControl
import dev.weave.net.ConnectionManager
import dev.weave.net.Discovery
import dev.weave.net.PcConnection
import dev.weave.net.Pairer
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

/** Process-wide singletons (manual DI: the graph is small). */
class WeaveApp : Application() {
  lateinit var identity: Identity private set
  lateinit var store: PairedPcStore private set
  lateinit var discovery: Discovery private set
  lateinit var connections: ConnectionManager private set
  lateinit var pairer: Pairer private set
  lateinit var freezeWatch: FreezeWatch private set
  lateinit var clipboard: ClipboardFeature private set
  lateinit var focus: FocusFeature private set
  lateinit var files: FileFeature private set
  lateinit var control: PcControl private set
  lateinit var phone: dev.weave.feature.PhoneFeature private set
  lateinit var remote: dev.weave.feature.RemoteFeature private set

  /** Background work that must outlive screens (transfers). */
  val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

  private val startedActivities = AtomicInteger()

  /** True while any of our activities is on screen. */
  val isVisible: Boolean get() = startedActivities.get() > 0

  /** The PC the user acts on: their chosen primary PC if connected, else any connected one. */
  fun targetPc(): PcConnection? =
    connections.target(getSharedPreferences("ui", Context.MODE_PRIVATE).getString("primaryPc", null))

  override fun onCreate() {
    super.onCreate()
    instance = this
    val version = BuildConfig.VERSION_NAME
    identity = Identity(this)
    store = PairedPcStore(this)
    discovery = Discovery(this)
    connections = ConnectionManager(this, identity, store, discovery, version)
    pairer = Pairer(this, identity, store, version)
    freezeWatch = FreezeWatch(this) { isVisible }
    clipboard = ClipboardFeature(this, connections)
    focus = FocusFeature(this, connections)
    files = FileFeature(this, connections, appScope)
    control = PcControl(connections, files)
    phone = dev.weave.feature.PhoneFeature(this, connections)
    remote = dev.weave.feature.RemoteFeature(connections)
    registerActivityLifecycleCallbacks(VisibilityTracker())
  }

  private inner class VisibilityTracker : ActivityLifecycleCallbacks {
    override fun onActivityStarted(activity: Activity) { startedActivities.incrementAndGet() }
    override fun onActivityStopped(activity: Activity) { startedActivities.decrementAndGet() }
    override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) = Unit
    override fun onActivityResumed(activity: Activity) = Unit
    override fun onActivityPaused(activity: Activity) = Unit
    override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit
    override fun onActivityDestroyed(activity: Activity) = Unit
  }

  companion object {
    lateinit var instance: WeaveApp private set
  }
}
