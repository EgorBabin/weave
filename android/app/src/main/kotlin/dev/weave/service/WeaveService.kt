package dev.weave.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleService
import androidx.lifecycle.lifecycleScope
import dev.weave.MainActivity
import dev.weave.R
import dev.weave.WeaveApp
import dev.weave.net.ConnState
import dev.weave.net.PcStatus
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.plus
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

/**
 * Foreground service (type connectedDevice) that keeps connections to paired PCs alive.
 * Runs only while at least one PC is paired.
 */
class WeaveService : LifecycleService() {
  private val app get() = application as WeaveApp

  override fun onCreate() {
    super.onCreate()
    createChannel(this)
    startInForeground(buildNotification(emptyList()))
    // Network and file I/O run off the main thread.
    app.connections.start(lifecycleScope + Dispatchers.Default)
    app.freezeWatch.start(lifecycleScope)
    app.focus.start()
    app.phone.start()
    lifecycleScope.launch {
      app.connections.statuses
        .map { list -> list.map { it.pc.name to it.state.javaClass } }
        .distinctUntilChanged()
        .collect {
          val statuses = app.connections.statuses.value
          if (app.store.pcs.value.isEmpty()) {
            stopSelf()
          } else {
            getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(statuses))
          }
        }
    }
  }

  override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
    super.onStartCommand(intent, flags, startId)
    if (intent?.action == ACTION_RECONNECT) app.connections.kickAll()
    return START_STICKY
  }

  override fun onDestroy() {
    app.focus.stop()
    app.phone.stop()
    app.freezeWatch.stop()
    app.connections.stop()
    super.onDestroy()
  }

  private fun startInForeground(notification: Notification) {
    val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE else 0
    try {
      ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, type)
    } catch (e: Exception) {
      // Android 12+ may refuse a background start (e.g. ForegroundServiceStartNotAllowedException).
      Log.w(TAG, "Cannot start foreground service", e)
      stopSelf()
    }
  }

  private fun buildNotification(statuses: List<PcStatus>): Notification {
    val connected = statuses.filter { it.state is ConnState.Connected }.map { it.pc.name }
    val text = when {
      connected.isNotEmpty() -> getString(R.string.status_connected_to, connected.joinToString())
      statuses.any { it.state == ConnState.NeedsRepair } -> getString(R.string.status_needs_repair)
      else -> getString(R.string.status_searching)
    }
    val open = PendingIntent.getActivity(
      this, 0, Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
      PendingIntent.FLAG_IMMUTABLE,
    )
    // One-tap "send clipboard" from anywhere: the transparent activity takes focus, reads, sends, closes.
    val sendClip = PendingIntent.getActivity(
      this, 1, Intent(this, dev.weave.ui.ClipboardActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
      PendingIntent.FLAG_IMMUTABLE,
    )
    return NotificationCompat.Builder(this, CHANNEL_ID)
      .setSmallIcon(R.drawable.ic_stat_weave)
      .setContentTitle(text)
      .setContentIntent(open)
      .apply { if (connected.isNotEmpty()) addAction(0, getString(R.string.tile_clipboard), sendClip) }
      .setOngoing(true)
      .setSilent(true)
      .setShowWhen(false)
      .setPriority(NotificationCompat.PRIORITY_LOW)
      .setCategory(NotificationCompat.CATEGORY_SERVICE)
      .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
      .build()
  }

  companion object {
    private const val TAG = "WeaveService"
    private const val CHANNEL_ID = "connection_v2"
    private const val NOTIFICATION_ID = 1
    const val ACTION_RECONNECT = "dev.weave.RECONNECT"

    fun start(context: Context, action: String? = null) {
      val intent = Intent(context, WeaveService::class.java).setAction(action)
      runCatching { ContextCompat.startForegroundService(context, intent) }
        .onFailure { Log.w(TAG, "startForegroundService failed", it) }
    }

    fun createChannel(context: Context) {
      if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
      val nm = context.getSystemService(NotificationManager::class.java)
      // LOW (not MIN): keeps the status-bar icon visible; some firmwares treat MIN services as expendable.
      val channel = NotificationChannel(CHANNEL_ID, context.getString(R.string.channel_connection), NotificationManager.IMPORTANCE_LOW)
        .apply { setShowBadge(false) }
      nm.createNotificationChannel(channel)
      nm.deleteNotificationChannel("connection") // v0.1 channel used IMPORTANCE_MIN
    }
  }
}
