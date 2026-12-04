package dev.weave

import android.Manifest
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import dev.weave.core.Setup
import dev.weave.core.SetupItem
import dev.weave.ui.HomeActions
import dev.weave.ui.HomeScreen
import dev.weave.ui.MainViewModel
import dev.weave.ui.QuickHandlers
import dev.weave.ui.QuickState
import dev.weave.ui.ScreenshotActivity
import dev.weave.ui.UiEvent
import dev.weave.ui.theme.WeaveTheme

class MainActivity : ComponentActivity() {
  private val vm: MainViewModel by viewModels()

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    enableEdgeToEdge()
    vm.ensureServiceRunning()

    setContent {
      WeaveTheme {
        val pcs by vm.pcs.collectAsStateWithLifecycle()
        val primary by vm.primary.collectAsStateWithLifecycle()
        val setup by vm.setup.collectAsStateWithLifecycle()
        val pairing by vm.pairing.collectAsStateWithLifecycle()
        val focusOn by vm.focusOn.collectAsStateWithLifecycle()
        val timer by vm.timer.collectAsStateWithLifecycle()
        val transfers by vm.transfers.collectAsStateWithLifecycle()
        val monitors by vm.monitors.collectAsStateWithLifecycle()
        val remoteTargets by vm.remoteTargets.collectAsStateWithLifecycle()
        var showTimer by rememberSaveable { mutableStateOf(false) }
        val snackbar = remember { SnackbarHostState() }

        val scanner = rememberLauncherForActivityResult(ScanContract()) { result -> vm.onScanned(result.contents) }
        val pickFiles = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
          // Keep read access for the whole transfer, even if this screen goes away.
          uris.forEach { runCatching { contentResolver.takePersistableUriPermission(it, Intent.FLAG_GRANT_READ_URI_PERMISSION) } }
          vm.sendFiles(uris)
        }
        val notificationPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
          // Denied twice → Android stops showing the dialog; send the user to settings instead.
          if (!granted && Build.VERSION.SDK_INT >= 33 &&
            !shouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS)
          ) {
            Setup.openNotificationSettings(this@MainActivity)
          }
          vm.refreshSetup()
        }
        val localNetwork = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
          vm.refreshSetup()
          if (granted && pcs.isNotEmpty()) vm.reconnect()
        }
        val bluetooth = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
          if (!granted && Build.VERSION.SDK_INT >= 31 && !shouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_CONNECT)) {
            Setup.openAppDetails(this@MainActivity)
          }
          vm.refreshSetup()
          vm.reconnect()
        }

        LaunchedEffect(Unit) {
          // Android 17 (API 37) gates LAN sockets and mDNS behind a runtime permission.
          if (Build.VERSION.SDK_INT >= 37) localNetwork.launch(PERMISSION_LOCAL_NETWORK)
        }
        LaunchedEffect(Unit) {
          vm.events.collect { e ->
            when (e) {
              is UiEvent.Message -> snackbar.showSnackbar(getString(e.res))
              is UiEvent.OpenScreenshot -> ScreenshotActivity.open(this@MainActivity, e.file)
              UiEvent.OpenDndAccess -> Setup.openDndAccess(this@MainActivity)
            }
          }
        }
        // Coming back from a settings screen: re-check what is still missing.
        LifecycleResumeEffect(Unit) {
          vm.refreshSetup()
          onPauseOrDispose { }
        }

        val actions = remember {
          HomeActions(
            addPc = {
              scanner.launch(
                ScanOptions()
                  .setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                  .setPrompt(getString(R.string.scan_prompt))
                  .setBeepEnabled(false)
                  .setOrientationLocked(false),
              )
            },
            dismissPairing = vm::dismissPairing,
            selectPrimary = vm::selectPrimary,
            saveAddress = vm::setManualHost,
            reconnect = vm::reconnect,
            remove = vm::unpair,
            fixSetup = { item ->
              when (item) {
                SetupItem.LocalNetwork -> if (shouldShowRequestPermissionRationale(PERMISSION_LOCAL_NETWORK)) {
                  localNetwork.launch(PERMISSION_LOCAL_NETWORK)
                } else {
                  Setup.openAppDetails(this@MainActivity)
                }
                SetupItem.Notifications ->
                  if (Build.VERSION.SDK_INT >= 33) notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
                  else Setup.openNotificationSettings(this@MainActivity)
                SetupItem.Battery -> Setup.openBatterySettings(this@MainActivity)
                SetupItem.Background -> Setup.openAppDetails(this@MainActivity)
                SetupItem.DndAccess -> Setup.openDndAccess(this@MainActivity)
                SetupItem.Bluetooth -> if (Build.VERSION.SDK_INT >= 31) bluetooth.launch(Manifest.permission.BLUETOOTH_CONNECT)
                SetupItem.Freezing -> Setup.openAntiFreeze(this@MainActivity)
              }
            },
            quick = QuickHandlers(
              focus = vm::toggleFocus,
              clipboard = { vm.sendClipboard() },
              screenshot = { vm.openScreenshotPicker() },
              sendFile = { pickFiles.launch(arrayOf("*/*")) },
              lock = vm::lockPc,
              timer = { showTimer = true },
            ),
            cancelTransfer = vm::cancelTransfer,
            setTimer = vm::setTimer,
            cancelTimer = vm::cancelTimer,
            powerNow = vm::power,
            pickMonitor = { vm.screenshot(it) },
            closeMonitors = vm::closeScreenshotPicker,
            openRemote = { vm.openRemotePicker() },
            pickRemote = { target, title -> vm.closeRemotePicker(); dev.weave.ui.RemoteActivity.open(this@MainActivity, target, title) },
            closeRemote = vm::closeRemotePicker,
          )
        }

        HomeScreen(
          pcs = pcs,
          primary = primary,
          setup = setup,
          pairing = pairing,
          phoneName = vm.phoneName,
          phoneFingerprint = vm.phoneFingerprint,
          quick = QuickState(focusOn, timer, transfers, monitors, remoteTargets),
          showTimer = showTimer,
          onDismissTimer = { showTimer = false },
          snackbar = snackbar,
          actions = actions,
        )
      }
    }
  }

  private companion object {
    const val PERMISSION_LOCAL_NETWORK = "android.permission.ACCESS_LOCAL_NETWORK"
  }
}
