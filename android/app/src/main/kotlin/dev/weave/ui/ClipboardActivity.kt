package dev.weave.ui

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.lifecycle.lifecycleScope
import dev.weave.WeaveApp
import kotlinx.coroutines.launch

/**
 * Invisible activity that exists for one reason: Android 10+ lets an app read the clipboard only while
 * one of its windows has input focus. It takes focus for a moment, sends the clipboard and closes.
 */
class ClipboardActivity : ComponentActivity() {
  private var sent = false

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    overridePendingTransitionCompat()
  }

  override fun onWindowFocusChanged(hasFocus: Boolean) {
    super.onWindowFocusChanged(hasFocus)
    if (!hasFocus || sent) return
    sent = true
    val app = application as WeaveApp
    lifecycleScope.launch {
      val pcId = app.targetPc()?.pc?.id
      val result = app.clipboard.sendCurrent(pcId)
      Toast.makeText(this@ClipboardActivity, clipboardMessage(result), Toast.LENGTH_SHORT).show()
      finish()
      overridePendingTransitionCompat()
    }
  }

  @Suppress("DEPRECATION")
  private fun overridePendingTransitionCompat() {
    if (Build.VERSION.SDK_INT >= 34) overrideActivityTransition(OVERRIDE_TRANSITION_OPEN, 0, 0)
    else overridePendingTransition(0, 0)
  }
}

/** Quick Settings tile "Send clipboard to PC". */
class ClipboardTileService : TileService() {
  override fun onStartListening() {
    qsTile?.apply {
      state = if ((application as WeaveApp).targetPc() != null) Tile.STATE_INACTIVE else Tile.STATE_UNAVAILABLE
      updateTile()
    }
  }

  @SuppressLint("StartActivityAndCollapseDeprecated")
  override fun onClick() {
    val intent = Intent(this, ClipboardActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    if (Build.VERSION.SDK_INT >= 34) {
      startActivityAndCollapse(PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE))
    } else {
      @Suppress("DEPRECATION")
      startActivityAndCollapse(intent)
    }
  }
}
