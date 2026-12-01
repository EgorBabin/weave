package dev.weave.feature

import android.annotation.SuppressLint
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.MediaPlayer
import android.media.RingtoneManager
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import dev.weave.R
import dev.weave.net.ConnectionManager
import dev.weave.protocol.BatteryStateBody
import dev.weave.protocol.LinkOpenBody
import dev.weave.protocol.PhoneTypes
import dev.weave.protocol.RingBody
import dev.weave.protocol.bodyAs

/** Battery reporting, "find my phone" and links sent from the PC (PROTOCOL.md §11). */
class PhoneFeature(private val context: Context, private val connections: ConnectionManager) {
  private val audio = context.getSystemService(AudioManager::class.java)
  private val notifications = NotificationManagerCompat.from(context)
  private val main = Handler(Looper.getMainLooper())
  private var receiver: BroadcastReceiver? = null
  private var last: BatteryStateBody? = null
  private var player: MediaPlayer? = null
  private var savedAlarmVolume = -1

  init {
    connections.addCapability(PhoneTypes.CAP_PHONE)
    connections.registerHandler(PhoneTypes.RING) { _, env -> main.post { if (env.bodyAs<RingBody>().ring) ring() else stopRing() } }
    connections.registerHandler(PhoneTypes.LINK_OPEN) { conn, env -> main.post { showLink(conn.pc.name, env.bodyAs()) } }
    connections.onSessionStarted { conn -> last?.let { conn.send(PhoneTypes.BATTERY_STATE, it) } }
    createChannels()
  }

  fun start() {
    if (receiver != null) return
    val r = object : BroadcastReceiver() {
      override fun onReceive(c: Context, i: Intent) = onBattery(i)
    }
    // ACTION_BATTERY_CHANGED is sticky: registering returns the current state immediately.
    ContextCompat.registerReceiver(context, r, IntentFilter(Intent.ACTION_BATTERY_CHANGED), ContextCompat.RECEIVER_NOT_EXPORTED)
      ?.let(::onBattery)
    receiver = r
  }

  fun stop() {
    receiver?.let { runCatching { context.unregisterReceiver(it) } }
    receiver = null
  }

  private fun onBattery(i: Intent) {
    val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
    val scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
    if (level < 0 || scale <= 0) return
    val status = i.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
    val state = BatteryStateBody(
      level = level * 100 / scale,
      charging = status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL,
    )
    if (state == last) return
    last = state
    connections.connected.forEach { it.send(PhoneTypes.BATTERY_STATE, state) }
  }

  // ---------- Find my phone ----------

  @SuppressLint("MissingPermission")
  fun ring() {
    if (player != null) return
    // Alarm usage plays through silent/vibrate mode; raise the alarm stream to max for the duration.
    savedAlarmVolume = audio.getStreamVolume(AudioManager.STREAM_ALARM)
    audio.setStreamVolume(AudioManager.STREAM_ALARM, audio.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0)
    val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM) ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
    player = runCatching {
      MediaPlayer().apply {
        setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build())
        setDataSource(context, uri)
        isLooping = true
        prepare()
        start()
      }
    }.onFailure { Log.w(TAG, "Cannot play alarm", it) }.getOrNull()

    val stop = PendingIntent.getBroadcast(context, 1, Intent(context, StopRingReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
    if (notifications.areNotificationsEnabled()) {
      notifications.notify(
        RING_ID,
        NotificationCompat.Builder(context, CHANNEL_RING)
          .setSmallIcon(R.drawable.ic_stat_weave)
          .setContentTitle(context.getString(R.string.ring_title))
          .setContentText(context.getString(R.string.ring_text))
          .setPriority(NotificationCompat.PRIORITY_MAX)
          .setCategory(NotificationCompat.CATEGORY_ALARM)
          .setOngoing(true)
          .setContentIntent(stop)
          .addAction(0, context.getString(R.string.ring_stop), stop)
          .build(),
      )
    }
    main.postDelayed({ stopRing() }, 30_000)
  }

  fun stopRing() {
    main.removeCallbacksAndMessages(null)
    player?.runCatching { stop(); release() }
    player = null
    if (savedAlarmVolume >= 0) audio.setStreamVolume(AudioManager.STREAM_ALARM, savedAlarmVolume, 0)
    savedAlarmVolume = -1
    notifications.cancel(RING_ID)
  }

  // ---------- Links from the PC ----------

  @SuppressLint("MissingPermission")
  private fun showLink(pcName: String, body: LinkOpenBody) {
    val text = body.text ?: body.url
    // The clipboard is the zero-tap path: the content is ready to paste.
    context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Weave", text))
    if (!notifications.areNotificationsEnabled()) return
    val isUrl = body.url.isNotEmpty()
    val b = NotificationCompat.Builder(context, CHANNEL_LINKS)
      .setSmallIcon(R.drawable.ic_stat_weave)
      .setContentTitle(context.getString(if (isUrl) R.string.link_from else R.string.text_from, pcName))
      .setContentText(text)
      .setStyle(NotificationCompat.BigTextStyle().bigText(text))
      .setPriority(NotificationCompat.PRIORITY_HIGH)
      .setAutoCancel(true)
    if (isUrl) {
      val open = Intent(Intent.ACTION_VIEW, Uri.parse(body.url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
      b.setContentIntent(PendingIntent.getActivity(context, body.url.hashCode(), open, PendingIntent.FLAG_IMMUTABLE))
    }
    notifications.notify(LINK_ID_BASE + (text.hashCode() and 0xfff), b.build())
  }

  private fun createChannels() {
    if (Build.VERSION.SDK_INT < 26) return
    val nm = context.getSystemService(NotificationManager::class.java)
    nm.createNotificationChannel(NotificationChannel(CHANNEL_RING, context.getString(R.string.channel_ring), NotificationManager.IMPORTANCE_HIGH)
      .apply { setSound(null, null) })
    nm.createNotificationChannel(NotificationChannel(CHANNEL_LINKS, context.getString(R.string.channel_links), NotificationManager.IMPORTANCE_HIGH))
  }

  companion object {
    private const val TAG = "WeavePhone"
    private const val CHANNEL_RING = "ring"
    private const val CHANNEL_LINKS = "links"
    private const val RING_ID = 4242
    private const val LINK_ID_BASE = 5000
  }
}

/** "Stop" on the find-my-phone notification. */
class StopRingReceiver : BroadcastReceiver() {
  override fun onReceive(context: Context, intent: Intent) {
    (context.applicationContext as dev.weave.WeaveApp).phone.stopRing()
  }
}
