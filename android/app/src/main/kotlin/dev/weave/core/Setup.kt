package dev.weave.core

import android.app.ActivityManager
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.core.app.NotificationManagerCompat

/**
 * What the phone must allow for Weave to stay connected in the background.
 * Aggressive firmwares (HiOS, MIUI, ColorOS…) kill background apps unless several switches are flipped.
 * This is the core of the onboarding wizard (module 8), reused on the home screen.
 */
enum class SetupItem {
  LocalNetwork,
  Notifications,
  Battery,
  Background,

  /** Needed by Focus to read and switch Do Not Disturb. */
  DndAccess,

  /** Bluetooth fallback when the PC can't be reached over the network (Android 12+ runtime permission). */
  Bluetooth,

  /** Detected at runtime by [FreezeWatch]: the firmware keeps freezing us despite the items above. */
  Freezing,
}

data class SetupState(val missing: List<SetupItem>) {
  val isComplete get() = missing.isEmpty()
}

object Setup {
  fun check(context: Context, frozenRecently: Boolean): SetupState {
    val missing = buildList {
      if (Build.VERSION.SDK_INT >= 37 &&
        context.checkSelfPermission(android.Manifest.permission.ACCESS_LOCAL_NETWORK) != android.content.pm.PackageManager.PERMISSION_GRANTED
      ) add(SetupItem.LocalNetwork)
      if (!NotificationManagerCompat.from(context).areNotificationsEnabled()) add(SetupItem.Notifications)
      val pm = context.getSystemService(PowerManager::class.java)
      if (!pm.isIgnoringBatteryOptimizations(context.packageName)) add(SetupItem.Battery)
      if (Build.VERSION.SDK_INT >= 28 && context.getSystemService(ActivityManager::class.java).isBackgroundRestricted) {
        add(SetupItem.Background)
      }
      if (!context.getSystemService(android.app.NotificationManager::class.java).isNotificationPolicyAccessGranted) {
        add(SetupItem.DndAccess)
      }
      if (dev.weave.net.BtLink.adapter(context) != null && !dev.weave.net.BtLink.hasPermission(context)) add(SetupItem.Bluetooth)
      if (frozenRecently) add(SetupItem.Freezing)
    }
    return SetupState(missing)
  }


  fun openBatterySettings(context: Context) {
    val pkg = Uri.parse("package:${context.packageName}")
    context.startFirst(
      Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, pkg),
      Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS),
      appDetails(context),
    )
  }

  fun openNotificationSettings(context: Context) {
    context.startFirst(
      Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName),
      appDetails(context),
    )
  }

  fun openAppDetails(context: Context) = context.startFirst(appDetails(context))

  fun openDndAccess(context: Context) = context.startFirst(
    Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS),
    appDetails(context),
  )

  /**
   * Where to lift background freezing: the app's own settings page, whose "Battery" entry offers
   * "Unrestricted" on stock Android, HiOS, MIUI and One UI alike. Autostart is not the culprit on HiOS.
   */
  fun openAntiFreeze(context: Context) = context.startFirst(appDetails(context))
  private fun appDetails(context: Context) =
    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${context.packageName}"))

  private fun Context.startFirst(vararg intents: Intent) {
    for (intent in intents) {
      try {
        startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        return
      } catch (_: ActivityNotFoundException) {
      } catch (_: SecurityException) {
      }
    }
  }
}
