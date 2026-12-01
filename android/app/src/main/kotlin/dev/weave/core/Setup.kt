package dev.weave.core

import android.app.ActivityManager
import android.content.ActivityNotFoundException
import android.content.ComponentName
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
  Notifications,
  Battery,
  Background,

  /** Needed by Focus to read and switch Do Not Disturb. */
  DndAccess,

  /** Detected at runtime by [FreezeWatch]: the firmware keeps freezing us despite the items above. */
  Freezing,
}

data class SetupState(val missing: List<SetupItem>) {
  val isComplete get() = missing.isEmpty()
}

object Setup {
  fun check(context: Context, frozenRecently: Boolean): SetupState {
    val missing = buildList {
      if (!NotificationManagerCompat.from(context).areNotificationsEnabled()) add(SetupItem.Notifications)
      val pm = context.getSystemService(PowerManager::class.java)
      if (!pm.isIgnoringBatteryOptimizations(context.packageName)) add(SetupItem.Battery)
      if (Build.VERSION.SDK_INT >= 28 && context.getSystemService(ActivityManager::class.java).isBackgroundRestricted) {
        add(SetupItem.Background)
      }
      if (!context.getSystemService(android.app.NotificationManager::class.java).isNotificationPolicyAccessGranted) {
        add(SetupItem.DndAccess)
      }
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

  /** Firmware screen that exempts us from background freezing (autostart / background whitelist). */
  fun openAntiFreeze(context: Context) = context.startFirst(*(autostartIntents(context) + appDetails(context)).toTypedArray())

  /** Known autostart screens (dontkillmyapp.com and AutoStarter), for the current manufacturer only. */
  private fun autostartIntents(context: Context): List<Intent> {
    val m = Build.MANUFACTURER.lowercase()
    val components = when {
      m in setOf("tecno", "infinix", "itel") || isInstalled(context, "com.transsion.phonemaster") -> listOf(
        "com.transsion.phonemaster" to "com.cyin.himgr.autostart.AutoStartActivity",
      )
      m in setOf("xiaomi", "redmi", "poco") -> listOf(
        "com.miui.securitycenter" to "com.miui.permcenter.autostart.AutoStartManagementActivity",
      )
      m in setOf("oppo", "realme", "oneplus") -> listOf(
        "com.coloros.safecenter" to "com.coloros.safecenter.permission.startup.StartupAppListActivity",
        "com.coloros.safecenter" to "com.coloros.safecenter.startupapp.StartupAppListActivity",
        "com.oplus.safecenter" to "com.oplus.safecenter.startupapp.StartupAppListActivity",
      )
      m == "vivo" -> listOf(
        "com.vivo.permissionmanager" to "com.vivo.permissionmanager.activity.BgStartUpManagerActivity",
        "com.iqoo.secure" to "com.iqoo.secure.ui.phoneoptimize.BgStartUpManager",
      )
      m in setOf("huawei", "honor") -> listOf(
        "com.huawei.systemmanager" to "com.huawei.systemmanager.startupmgr.ui.StartupNormalAppListActivity",
        "com.huawei.systemmanager" to "com.huawei.systemmanager.optimize.process.ProtectActivity",
      )
      else -> emptyList()
    }
    return components.map { (pkg, cls) -> Intent().setComponent(ComponentName(pkg, cls)) }
  }

  private fun isInstalled(context: Context, pkg: String) =
    runCatching { context.packageManager.getPackageInfo(pkg, 0) }.isSuccess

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
