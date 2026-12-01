package dev.weave.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import dev.weave.WeaveApp

/** Restarts the connection service after reboot or app update (connectedDevice FGS is allowed from boot). */
class BootReceiver : BroadcastReceiver() {
  override fun onReceive(context: Context, intent: Intent) {
    when (intent.action) {
      Intent.ACTION_BOOT_COMPLETED, Intent.ACTION_MY_PACKAGE_REPLACED, ACTION_QUICKBOOT -> {
        val app = context.applicationContext as WeaveApp
        if (app.store.pcs.value.isNotEmpty()) WeaveService.start(context)
      }
    }
  }

  private companion object {
    // Some OEM firmwares (HiOS, MIUI) send this instead of / in addition to BOOT_COMPLETED.
    const val ACTION_QUICKBOOT = "android.intent.action.QUICKBOOT_POWERON"
  }
}
