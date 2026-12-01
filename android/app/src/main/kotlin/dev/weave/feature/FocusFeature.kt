package dev.weave.feature

import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.media.AudioManager
import android.os.SystemClock
import android.util.Log
import androidx.core.content.ContextCompat
import dev.weave.net.ConnectionManager
import dev.weave.net.PcConnection
import dev.weave.protocol.Capabilities
import dev.weave.protocol.FeatureTypes
import dev.weave.protocol.FocusStateBody
import dev.weave.protocol.bodyAs
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * Focus sync (PROTOCOL.md §8): Do Not Disturb and silent/vibrate, both ways, whatever turned them on
 * (user, schedule, TickTick…) — we watch the resulting system state, not who changed it.
 *
 * Android 15+ note: for apps targeting API 35+, setInterruptionFilter() toggles an implicit zen rule owned
 * by Weave. Turning it off therefore cannot end DND that the *user* started on the phone; README lists this.
 */
class FocusFeature(private val context: Context, private val connections: ConnectionManager) {
  private val nm = context.getSystemService(NotificationManager::class.java)
  private val audio = context.getSystemService(AudioManager::class.java)
  private val _dnd = MutableStateFlow(isDndOn())
  private var lastSilent = isSilent()
  private var receiver: BroadcastReceiver? = null
  private val dndGuard = Guard()
  private val silentGuard = Guard()

  val dnd: StateFlow<Boolean> = _dnd.asStateFlow()
  val hasPolicyAccess: Boolean get() = nm.isNotificationPolicyAccessGranted

  init {
    connections.addCapability(Capabilities.FOCUS)
    connections.registerHandler(FeatureTypes.FOCUS_STATE) { from, env -> applyRemote(from, env.bodyAs()) }
    connections.onSessionStarted { conn ->
      if (conn.supports(Capabilities.FOCUS)) conn.send(FeatureTypes.FOCUS_STATE, FocusStateBody(isDndOn(), isSilent()))
    }
  }

  /** Watch system changes while the service runs. */
  fun start() {
    if (receiver != null) return
    val r = object : BroadcastReceiver() {
      override fun onReceive(c: Context, intent: Intent) = onLocalChange()
    }
    val filter = IntentFilter().apply {
      addAction(NotificationManager.ACTION_INTERRUPTION_FILTER_CHANGED)
      addAction(AudioManager.RINGER_MODE_CHANGED_ACTION)
    }
    ContextCompat.registerReceiver(context, r, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
    receiver = r
  }

  fun stop() {
    receiver?.let { runCatching { context.unregisterReceiver(it) } }
    receiver = null
  }

  /** In-app Focus button. Returns false if Weave lacks "Do Not Disturb" access. */
  fun setDnd(on: Boolean): Boolean {
    if (!hasPolicyAccess) return false
    nm.setInterruptionFilter(if (on) NotificationManager.INTERRUPTION_FILTER_PRIORITY else NotificationManager.INTERRUPTION_FILTER_ALL)
    return true
  }

  private fun onLocalChange() {
    val dnd = isDndOn()
    val silent = isSilent()
    var sendDnd: Boolean? = null
    var sendSilent: Boolean? = null
    if (dnd != _dnd.value) {
      _dnd.value = dnd
      if (!dndGuard.isEcho(dnd)) sendDnd = dnd
    }
    if (silent != lastSilent) {
      lastSilent = silent
      if (!silentGuard.isEcho(silent)) sendSilent = silent
    }
    if (sendDnd != null || sendSilent != null) {
      Log.i(TAG, "Local focus change dnd=$sendDnd silent=$sendSilent")
      connections.connected.filter { it.supports(Capabilities.FOCUS) }
        .forEach { it.send(FeatureTypes.FOCUS_STATE, FocusStateBody(sendDnd, sendSilent)) }
    }
  }

  private fun applyRemote(from: PcConnection, body: FocusStateBody) {
    body.dnd?.let { want ->
      if (want != isDndOn() && hasPolicyAccess) {
        dndGuard.remember(want)
        setDnd(want)
      }
    }
    body.silent?.let { want ->
      if (want != isSilent()) {
        silentGuard.remember(want)
        // PC muted → vibrate (silent would also need DND access and surprises people more).
        runCatching { audio.ringerMode = if (want) AudioManager.RINGER_MODE_VIBRATE else AudioManager.RINGER_MODE_NORMAL }
          .onFailure { Log.w(TAG, "Cannot change ringer mode", it) }
      }
    }
    connections.connected.filter { it !== from && it.supports(Capabilities.FOCUS) }
      .forEach { it.send(FeatureTypes.FOCUS_STATE, body) }
  }

  private fun isDndOn() = nm.currentInterruptionFilter.let {
    it != NotificationManager.INTERRUPTION_FILTER_ALL && it != NotificationManager.INTERRUPTION_FILTER_UNKNOWN
  }

  private fun isSilent() = audio.ringerMode != AudioManager.RINGER_MODE_NORMAL

  /** Loop protection: ignore the local echo of a value we just applied for a peer (5 s window). */
  private class Guard {
    private var value: Boolean? = null
    private var at = 0L
    fun remember(v: Boolean) { value = v; at = SystemClock.elapsedRealtime() }
    fun isEcho(v: Boolean) = value == v && SystemClock.elapsedRealtime() - at < 5_000
  }

  private companion object {
    const val TAG = "WeaveFocus"
  }
}
