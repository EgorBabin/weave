package dev.weave.core

import android.content.Context
import android.os.SystemClock
import androidx.core.content.edit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/**
 * Detects that the firmware froze our process (HiOS "Hiber", MIUI, ColorOS…), which no API reports.
 *
 * A ticker runs every [TICK_MS] on the uptime clock. Deep sleep stops uptime, so an idle phone shows
 * no gap; a frozen process misses ticks while uptime keeps running, so the gap reveals the freeze.
 * After [CLEAN_MS] of uninterrupted ticking in the background we conclude the freezing has stopped.
 */
class FreezeWatch(context: Context, private val isAppVisible: () -> Boolean) {
  private val prefs = context.getSharedPreferences("freeze", Context.MODE_PRIVATE)
  private val _frozenRecently = MutableStateFlow(prefs.getBoolean(KEY_FROZEN, false))
  private var job: Job? = null

  /** True while the system keeps freezing Weave in the background. */
  val frozenRecently: StateFlow<Boolean> = _frozenRecently.asStateFlow()

  fun start(scope: CoroutineScope) {
    if (job?.isActive == true) return
    job = scope.launch {
      var last = SystemClock.uptimeMillis()
      var cleanSince = last
      while (isActive) {
        delay(TICK_MS)
        val now = SystemClock.uptimeMillis()
        val gap = now - last
        last = now
        when {
          gap > FREEZE_GAP_MS -> {
            set(true)
            cleanSince = now
          }
          isAppVisible() -> cleanSince = now // only background time proves anything
          now - cleanSince >= CLEAN_MS -> set(false)
        }
      }
    }
  }

  fun stop() {
    job?.cancel()
    job = null
  }

  private fun set(frozen: Boolean) {
    if (_frozenRecently.value == frozen) return
    _frozenRecently.value = frozen
    prefs.edit { putBoolean(KEY_FROZEN, frozen) }
  }

  internal companion object {
    const val TICK_MS = 2_000L
    const val FREEZE_GAP_MS = 7_000L
    const val CLEAN_MS = 90_000L
    private const val KEY_FROZEN = "frozenRecently"
  }
}
