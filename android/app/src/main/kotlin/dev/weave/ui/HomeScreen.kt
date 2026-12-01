package dev.weave.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Add
import androidx.compose.material.icons.outlined.BatteryAlert
import androidx.compose.material.icons.outlined.Bedtime
import androidx.compose.material.icons.outlined.Check
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.ExpandMore
import androidx.compose.material.icons.outlined.Laptop
import androidx.compose.material.icons.outlined.Lock
import androidx.compose.material.icons.outlined.Notifications
import androidx.compose.material.icons.outlined.PowerSettingsNew
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material.icons.outlined.AcUnit
import androidx.compose.material.icons.outlined.Screenshot
import androidx.compose.material.icons.outlined.Sync
import androidx.compose.material.icons.outlined.UploadFile
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import dev.weave.R
import dev.weave.core.SetupItem
import dev.weave.core.SetupState
import dev.weave.net.ConnState
import dev.weave.net.PcStatus
import dev.weave.protocol.Fingerprint
import dev.weave.ui.theme.AuroraBrush
import dev.weave.ui.theme.IdleBrush
import dev.weave.ui.theme.Online
import dev.weave.ui.theme.Pending
import kotlinx.coroutines.delay

/** Callbacks from the home screen; grouped to keep the signature readable. */
class HomeActions(
  val addPc: () -> Unit,
  val dismissPairing: () -> Unit,
  val selectPrimary: (String) -> Unit,
  val saveAddress: (String, String) -> Unit,
  val reconnect: () -> Unit,
  val remove: (String) -> Unit,
  val fixSetup: (SetupItem) -> Unit,
  val quick: QuickHandlers,
  val cancelTransfer: (String) -> Unit,
  val setTimer: (String, Int) -> Unit,
  val cancelTimer: () -> Unit,
  val powerNow: (String) -> Unit,
  val pickMonitor: (String) -> Unit,
  val closeMonitors: () -> Unit,
)

/** Live data for the quick-action area. */
class QuickState(
  val focusOn: Boolean,
  val timer: dev.weave.feature.PcTimer?,
  val transfers: List<dev.weave.feature.Transfer>,
  val monitors: MonitorsUi,
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(
  pcs: List<PcStatus>,
  primary: PcStatus?,
  setup: SetupState,
  pairing: PairingUi,
  phoneName: String,
  phoneFingerprint: String,
  quick: QuickState,
  showTimer: Boolean,
  onDismissTimer: () -> Unit,
  snackbar: androidx.compose.material3.SnackbarHostState,
  actions: HomeActions,
) {
  var showDetails by rememberSaveable { mutableStateOf(false) }
  var showPicker by rememberSaveable { mutableStateOf(false) }

  Scaffold(
    topBar = { TopAppBar(title = { Text(stringResource(R.string.app_name)) }) },
    snackbarHost = { androidx.compose.material3.SnackbarHost(snackbar) },
  ) { padding ->
    Column(
      Modifier
        .fillMaxSize()
        .padding(padding)
        .verticalScroll(rememberScrollState())
        .padding(horizontal = 20.dp, vertical = 8.dp),
      verticalArrangement = Arrangement.spacedBy(20.dp),
    ) {
      if (primary == null) {
        EmptyHero(actions.addPc)
      } else {
        PcHero(primary, onOpen = { showDetails = true }, onSwitch = { showPicker = true })
        if (!setup.isComplete) SetupCard(setup, actions.fixSetup)
        TransfersCard(quick.transfers, actions.cancelTransfer)
        QuickActionsGrid(primary.state is ConnState.Connected, quick.focusOn, quick.timer, actions.quick)
      }
      Text(
        stringResource(R.string.this_phone, phoneName, Fingerprint.pretty(phoneFingerprint)),
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.fillMaxWidth(),
        textAlign = TextAlign.Center,
      )
    }
  }

  if (showDetails && primary != null) {
    PcDetailsSheet(
      status = primary,
      onDismiss = { showDetails = false },
      onSaveAddress = { actions.saveAddress(primary.pc.id, it) },
      onReconnect = actions.reconnect,
      onRemove = { showDetails = false; actions.remove(primary.pc.id) },
    )
  }
  if (showPicker) {
    PcPickerSheet(
      pcs = pcs,
      selectedId = primary?.pc?.id,
      onSelect = { actions.selectPrimary(it); showPicker = false },
      onAdd = { showPicker = false; actions.addPc() },
      onDismiss = { showPicker = false },
    )
  }
  PairingDialog(pairing, actions.dismissPairing)
  if (showTimer) TimerSheet(quick.timer, actions.setTimer, actions.cancelTimer, actions.powerNow, onDismissTimer)
  ScreenshotSheet(quick.monitors, actions.pickMonitor, actions.closeMonitors)
}

// ---------- Hero ----------

private val heroBrush = AuroraBrush

@Composable
private fun EmptyHero(onAddPc: () -> Unit) {
  Column(
    Modifier.fillMaxWidth().padding(top = 48.dp),
    horizontalAlignment = Alignment.CenterHorizontally,
  ) {
    Box(Modifier.size(112.dp).clip(CircleShape).background(heroBrush), contentAlignment = Alignment.Center) {
      Icon(Icons.Outlined.Laptop, null, Modifier.size(56.dp), tint = Color.White)
    }
    Spacer(Modifier.height(24.dp))
    Text(stringResource(R.string.home_empty_title), style = MaterialTheme.typography.headlineSmall)
    Spacer(Modifier.height(8.dp))
    Text(
      stringResource(R.string.home_empty_text),
      style = MaterialTheme.typography.bodyLarge,
      color = MaterialTheme.colorScheme.onSurfaceVariant,
      textAlign = TextAlign.Center,
    )
    Spacer(Modifier.height(28.dp))
    Button(onClick = onAddPc) {
      Icon(Icons.Outlined.QrCodeScanner, null)
      Spacer(Modifier.width(8.dp))
      Text(stringResource(R.string.add_pc))
    }
  }
}

@Composable
private fun PcHero(status: PcStatus, onOpen: () -> Unit, onSwitch: () -> Unit) {
  val connected = status.state is ConnState.Connected
  Surface(
    shape = RoundedCornerShape(28.dp),
    color = MaterialTheme.colorScheme.surfaceContainerHigh,
    modifier = Modifier.fillMaxWidth().clickable(onClick = onOpen),
  ) {
    Column(Modifier.padding(vertical = 28.dp, horizontal = 20.dp), horizontalAlignment = Alignment.CenterHorizontally) {
      Box(
        Modifier
          .size(96.dp)
          .clip(CircleShape)
          .background(if (connected) heroBrush else IdleBrush),
        contentAlignment = Alignment.Center,
      ) {
        Icon(Icons.Outlined.Laptop, null, Modifier.size(48.dp), tint = Color.White)
      }
      Spacer(Modifier.height(16.dp))
      Row(
        Modifier.clip(RoundedCornerShape(12.dp)).clickable(onClick = onSwitch).padding(horizontal = 8.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
      ) {
        Text(status.pc.name, style = MaterialTheme.typography.headlineSmall)
        Icon(Icons.Outlined.ExpandMore, stringResource(R.string.switch_pc), tint = MaterialTheme.colorScheme.onSurfaceVariant)
      }
      Spacer(Modifier.height(8.dp))
      StatusPill(status.state)
    }
  }
}

@Composable
private fun StatusPill(state: ConnState) {
  Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHighest) {
    Row(Modifier.padding(horizontal = 14.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
      Box(Modifier.size(8.dp).background(stateColor(state), CircleShape))
      Spacer(Modifier.width(8.dp))
      Text(stateText(state), style = MaterialTheme.typography.labelLarge)
    }
  }
}

@Composable
private fun stateColor(state: ConnState): Color = when (state) {
  is ConnState.Connected -> Online
  ConnState.Connecting -> Pending
  ConnState.NeedsRepair -> MaterialTheme.colorScheme.error
  else -> MaterialTheme.colorScheme.outline
}

@Composable
private fun stateText(state: ConnState): String = when (state) {
  is ConnState.Connected -> stringResource(R.string.state_connected_short)
  ConnState.Connecting -> stringResource(R.string.state_connecting)
  ConnState.NeedsRepair -> stringResource(R.string.state_needs_repair)
  ConnState.Idle -> stringResource(R.string.state_idle)
  is ConnState.Waiting -> {
    val secondsLeft by produceState(initialValue = 0L, state.retryAt) {
      while (true) {
        value = ((state.retryAt - System.currentTimeMillis()) / 1000).coerceAtLeast(0)
        delay(1000)
      }
    }
    stringResource(R.string.state_waiting, secondsLeft.toInt())
  }
}

// ---------- Background setup ----------

@Composable
private fun SetupCard(setup: SetupState, onFix: (SetupItem) -> Unit) {
  Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.errorContainer) {
    Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
      Text(stringResource(R.string.setup_title), style = MaterialTheme.typography.titleMedium,
        color = MaterialTheme.colorScheme.onErrorContainer)
      Text(stringResource(R.string.setup_text), style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onErrorContainer)
      setup.missing.forEach { item ->
        HorizontalDivider(color = MaterialTheme.colorScheme.onErrorContainer.copy(alpha = 0.15f))
        SetupRow(item, onFix)
      }
    }
  }
}

@Composable
private fun SetupRow(item: SetupItem, onFix: (SetupItem) -> Unit) {
  val (icon, title, desc) = when (item) {
    SetupItem.Notifications -> Triple(Icons.Outlined.Notifications, R.string.setup_notifications, R.string.setup_notifications_desc)
    SetupItem.Battery -> Triple(Icons.Outlined.BatteryAlert, R.string.setup_battery, R.string.setup_battery_desc)
    SetupItem.Background -> Triple(Icons.Outlined.Sync, R.string.setup_background, R.string.setup_background_desc)
    SetupItem.DndAccess -> Triple(Icons.Outlined.Bedtime, R.string.setup_dnd, R.string.setup_dnd_desc)
    SetupItem.Freezing -> Triple(Icons.Outlined.AcUnit, R.string.setup_freezing, R.string.setup_freezing_desc)
  }
  val fg = MaterialTheme.colorScheme.onErrorContainer
  Column {
    Row(verticalAlignment = Alignment.CenterVertically) {
      Icon(icon, null, tint = fg)
      Spacer(Modifier.width(12.dp))
      Column(Modifier.weight(1f)) {
        Text(stringResource(title), style = MaterialTheme.typography.titleSmall, color = fg)
        Text(stringResource(desc), style = MaterialTheme.typography.bodySmall, color = fg.copy(alpha = 0.8f))
      }
    }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {

      TextButton(onClick = { onFix(item) }) {
        Text(stringResource(if (item == SetupItem.Notifications) R.string.allow else R.string.open), color = fg)
      }
    }
  }
}

// ---------- Sheets & dialogs ----------

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PcPickerSheet(
  pcs: List<PcStatus>,
  selectedId: String?,
  onSelect: (String) -> Unit,
  onAdd: () -> Unit,
  onDismiss: () -> Unit,
) {
  ModalBottomSheet(onDismissRequest = onDismiss) {
    Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 32.dp)) {
      Text(stringResource(R.string.switch_pc), style = MaterialTheme.typography.titleLarge)
      Spacer(Modifier.height(8.dp))
      pcs.forEach { s ->
        Row(
          Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).clickable { onSelect(s.pc.id) }.padding(vertical = 12.dp),
          verticalAlignment = Alignment.CenterVertically,
        ) {
          Box(Modifier.size(10.dp).background(stateColor(s.state), CircleShape))
          Spacer(Modifier.width(12.dp))
          Column(Modifier.weight(1f)) {
            Text(s.pc.name, style = MaterialTheme.typography.titleMedium)
            Text(stateText(s.state), style = MaterialTheme.typography.bodySmall,
              color = MaterialTheme.colorScheme.onSurfaceVariant)
          }
          if (s.pc.id == selectedId) Icon(Icons.Outlined.Check, null, tint = MaterialTheme.colorScheme.primary)
        }
      }
      Spacer(Modifier.height(8.dp))
      OutlinedButton(onClick = onAdd, modifier = Modifier.fillMaxWidth()) {
        Icon(Icons.Outlined.Add, null)
        Spacer(Modifier.width(8.dp))
        Text(stringResource(R.string.add_pc))
      }
    }
  }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PcDetailsSheet(
  status: PcStatus,
  onDismiss: () -> Unit,
  onSaveAddress: (String) -> Unit,
  onReconnect: () -> Unit,
  onRemove: () -> Unit,
) {
  var address by remember(status.pc.id) { mutableStateOf(status.pc.manualHost.orEmpty()) }
  var confirmRemove by remember { mutableStateOf(false) }
  val connectedTo = (status.state as? ConnState.Connected)?.address

  ModalBottomSheet(onDismissRequest = onDismiss) {
    Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 32.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
      Text(status.pc.name, style = MaterialTheme.typography.headlineSmall)
      StatusPill(status.state)
      if (connectedTo != null) {
        Text(stringResource(R.string.connected_via, connectedTo), style = MaterialTheme.typography.bodyMedium,
          color = MaterialTheme.colorScheme.onSurfaceVariant)
      }
      Text(
        stringResource(R.string.fingerprint, Fingerprint.pretty(status.pc.fingerprint)),
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
      )
      OutlinedTextField(
        value = address,
        onValueChange = { address = it },
        label = { Text(stringResource(R.string.pc_address)) },
        supportingText = { Text(stringResource(R.string.pc_address_hint)) },
        singleLine = true,
        modifier = Modifier.fillMaxWidth(),
      )
      Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        FilledTonalButton(onClick = { onSaveAddress(address); onReconnect() }) { Text(stringResource(R.string.save)) }
        OutlinedButton(onClick = onReconnect) { Text(stringResource(R.string.reconnect)) }
        Spacer(Modifier.weight(1f))
        TextButton(onClick = { confirmRemove = true }) {
          Text(stringResource(R.string.remove), color = MaterialTheme.colorScheme.error)
        }
      }
    }
  }

  if (confirmRemove) {
    AlertDialog(
      onDismissRequest = { confirmRemove = false },
      text = { Text(stringResource(R.string.remove_confirm, status.pc.name)) },
      confirmButton = { TextButton(onClick = { confirmRemove = false; onRemove() }) { Text(stringResource(R.string.remove)) } },
      dismissButton = { TextButton(onClick = { confirmRemove = false }) { Text(stringResource(R.string.cancel)) } },
    )
  }
}

@Composable
private fun PairingDialog(state: PairingUi, onDismiss: () -> Unit) {
  when (state) {
    PairingUi.None -> Unit
    is PairingUi.InProgress -> AlertDialog(
      onDismissRequest = {},
      confirmButton = {},
      text = {
        Row(verticalAlignment = Alignment.CenterVertically) {
          CircularProgressIndicator(Modifier.size(24.dp))
          Spacer(Modifier.width(16.dp))
          Text(stringResource(R.string.pairing_in_progress, state.pcName))
        }
      },
    )
    is PairingUi.Success -> {
      LaunchedEffect(state) { delay(1500); onDismiss() }
      AlertDialog(
        onDismissRequest = onDismiss,
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.ok)) } },
        text = { Text(stringResource(R.string.pairing_success, state.pcName)) },
      )
    }
    is PairingUi.Error -> AlertDialog(
      onDismissRequest = onDismiss,
      title = { Text(stringResource(R.string.pairing_failed)) },
      text = {
        Text(
          when (state.kind) {
            PairingUi.Kind.Invalid -> stringResource(R.string.pairing_err_invalid)
            PairingUi.Kind.Unreachable -> stringResource(R.string.pairing_err_unreachable, state.detail)
            PairingUi.Kind.Expired -> stringResource(R.string.pairing_err_expired)
            PairingUi.Kind.BadProof -> stringResource(R.string.pairing_err_bad_proof)
            PairingUi.Kind.Generic -> stringResource(R.string.pairing_err_generic, state.detail)
          },
        )
      },
      confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.ok)) } },
    )
  }
}
