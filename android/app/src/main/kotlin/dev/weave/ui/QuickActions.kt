package dev.weave.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Bedtime
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.Lock
import androidx.compose.material.icons.outlined.Monitor
import androidx.compose.material.icons.outlined.PowerSettingsNew
import androidx.compose.material.icons.outlined.Screenshot
import androidx.compose.material.icons.outlined.UploadFile
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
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
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import dev.weave.R
import dev.weave.feature.PcTimer
import dev.weave.feature.Transfer
import java.text.DateFormat
import java.util.Date
import kotlinx.coroutines.delay

class QuickHandlers(
  val focus: () -> Unit,
  val clipboard: () -> Unit,
  val screenshot: () -> Unit,
  val sendFile: () -> Unit,
  val lock: () -> Unit,
  val timer: () -> Unit,
)

@Composable
fun QuickActionsGrid(connected: Boolean, focusOn: Boolean, timer: PcTimer?, h: QuickHandlers) {
  val timeFmt = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }
  Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
    Text(stringResource(R.string.quick_actions), style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(start = 4.dp))
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
      // Focus works on the phone itself and syncs when connected, so it is always enabled.
      Tile(Icons.Outlined.Bedtime, stringResource(R.string.qa_focus),
        stringResource(if (focusOn) R.string.qa_on else R.string.qa_off), true, focusOn, Modifier.weight(1f), h.focus)
      Tile(Icons.Outlined.ContentPaste, stringResource(R.string.qa_clipboard), stringResource(R.string.qa_clipboard_hint),
        connected, false, Modifier.weight(1f), h.clipboard)
    }
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
      Tile(Icons.Outlined.Screenshot, stringResource(R.string.qa_screenshot), stringResource(R.string.qa_screenshot_hint),
        connected, false, Modifier.weight(1f), h.screenshot)
      Tile(Icons.Outlined.UploadFile, stringResource(R.string.qa_send_file), stringResource(R.string.qa_send_file_hint),
        connected, false, Modifier.weight(1f), h.sendFile)
    }
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
      Tile(Icons.Outlined.Lock, stringResource(R.string.qa_lock), stringResource(R.string.qa_lock_hint),
        connected, false, Modifier.weight(1f), h.lock)
      Tile(Icons.Outlined.PowerSettingsNew, stringResource(R.string.qa_timer),
        timer?.let { stringResource(R.string.qa_timer_active, timeFmt.format(Date(it.at))) } ?: stringResource(R.string.qa_timer_hint),
        connected, timer != null, Modifier.weight(1f), h.timer)
    }
  }
}

@Composable
private fun Tile(
  icon: ImageVector,
  label: String,
  subtitle: String,
  enabled: Boolean,
  active: Boolean,
  modifier: Modifier,
  onClick: () -> Unit,
) {
  val colors = MaterialTheme.colorScheme
  Surface(
    shape = RoundedCornerShape(24.dp),
    color = if (active) colors.primary else colors.surfaceContainerHigh,
    contentColor = if (active) colors.onPrimary else colors.onSurface,
    modifier = modifier.clip(RoundedCornerShape(24.dp)).clickable(enabled = enabled, onClick = onClick),
  ) {
    Column(Modifier.padding(16.dp).alpha(if (enabled) 1f else 0.4f)) {
      androidx.compose.foundation.layout.Box(
        Modifier.size(40.dp).androidxBackground(if (active) colors.onPrimary.copy(alpha = 0.2f) else colors.primaryContainer),
        contentAlignment = Alignment.Center,
      ) {
        Icon(icon, null, Modifier.size(22.dp), tint = if (active) colors.onPrimary else colors.primary)
      }
      Spacer(Modifier.height(14.dp))
      Text(label, style = MaterialTheme.typography.titleSmall, fontWeight = androidx.compose.ui.text.font.FontWeight.SemiBold)
      Text(subtitle, style = MaterialTheme.typography.bodySmall,
        color = if (active) colors.onPrimary.copy(alpha = 0.85f) else colors.onSurfaceVariant)
    }
  }
}

private fun Modifier.androidxBackground(color: androidx.compose.ui.graphics.Color) =
  this.then(Modifier.background(color, RoundedCornerShape(12.dp)))
// ---------- Shutdown timer ----------

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TimerSheet(
  timer: PcTimer?,
  onSet: (action: String, minutes: Int) -> Unit,
  onCancel: () -> Unit,
  onPowerNow: (String) -> Unit,
  onDismiss: () -> Unit,
) {
  var action by rememberSaveable { mutableStateOf("shutdown") }
  var confirm by remember { mutableStateOf<String?>(null) }
  val timeFmt = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }

  ModalBottomSheet(onDismissRequest = onDismiss) {
    Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 32.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
      Text(stringResource(R.string.qa_timer), style = MaterialTheme.typography.headlineSmall)

      if (timer != null) {
        val left by produceState(0L, timer.at) {
          while (true) { value = ((timer.at - System.currentTimeMillis()) / 1000).coerceAtLeast(0); delay(1000) }
        }
        Surface(shape = RoundedCornerShape(20.dp), color = MaterialTheme.colorScheme.primaryContainer) {
          Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
              Text(stringResource(R.string.timer_scheduled, actionLabel(timer.action), timeFmt.format(Date(timer.at))),
                style = MaterialTheme.typography.titleMedium)
              Text(stringResource(R.string.timer_left, left / 3600, left / 60 % 60, left % 60), style = MaterialTheme.typography.bodyMedium)
            }
            FilledTonalButton(onClick = onCancel) { Text(stringResource(R.string.cancel)) }
          }
        }
      }

      SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        listOf("shutdown", "sleep").forEachIndexed { i, a ->
          SegmentedButton(selected = action == a, onClick = { action = a }, shape = SegmentedButtonDefaults.itemShape(i, 2)) {
            Text(actionLabel(a))
          }
        }
      }
      Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        listOf(15, 30, 60, 120).forEach { m ->
          FilterChip(selected = false, onClick = { onSet(action, m); onDismiss() },
            label = { Text(if (m < 60) stringResource(R.string.minutes_short, m) else stringResource(R.string.hours_short, m / 60)) })
        }
      }

      Text(stringResource(R.string.timer_now), style = MaterialTheme.typography.titleSmall)
      Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        listOf("sleep", "restart", "shutdown").forEach { a ->
          OutlinedButton(onClick = { confirm = a }) { Text(actionLabel(a)) }
        }
      }
    }
  }

  confirm?.let { a ->
    AlertDialog(
      onDismissRequest = { confirm = null },
      text = { Text(stringResource(R.string.power_confirm, actionLabel(a))) },
      confirmButton = { TextButton(onClick = { confirm = null; onPowerNow(a); onDismiss() }) { Text(actionLabel(a)) } },
      dismissButton = { TextButton(onClick = { confirm = null }) { Text(stringResource(R.string.cancel)) } },
    )
  }
}

@Composable
private fun actionLabel(action: String) = stringResource(
  when (action) {
    "sleep" -> R.string.power_sleep
    "restart" -> R.string.power_restart
    "hibernate" -> R.string.power_hibernate
    else -> R.string.power_shutdown
  },
)

// ---------- Screenshot ----------

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScreenshotSheet(state: MonitorsUi, onPick: (String) -> Unit, onDismiss: () -> Unit) {
  if (state == MonitorsUi.Hidden) return
  ModalBottomSheet(onDismissRequest = onDismiss) {
    Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 32.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
      Text(stringResource(R.string.qa_screenshot), style = MaterialTheme.typography.headlineSmall)
      when (state) {
        MonitorsUi.Loading, MonitorsUi.Capturing -> Row(Modifier.padding(vertical = 16.dp), verticalAlignment = Alignment.CenterVertically) {
          CircularProgressIndicator(Modifier.size(24.dp))
          Spacer(Modifier.width(16.dp))
          Text(stringResource(if (state == MonitorsUi.Capturing) R.string.screenshot_capturing else R.string.screenshot_loading))
        }
        is MonitorsUi.Ready -> {
          state.monitors.forEach { m ->
            MonitorRow(m.name + if (m.primary) " · " + stringResource(R.string.screenshot_primary) else "", "${m.width} × ${m.height}") { onPick(m.id) }
          }
          if (state.monitors.size > 1) MonitorRow(stringResource(R.string.screenshot_all), "") { onPick("all") }
        }
        MonitorsUi.Hidden -> Unit
      }
    }
  }
}

@Composable
private fun MonitorRow(title: String, subtitle: String, onClick: () -> Unit) {
  Row(
    Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).clickable(onClick = onClick).padding(vertical = 12.dp, horizontal = 4.dp),
    verticalAlignment = Alignment.CenterVertically,
  ) {
    Icon(Icons.Outlined.Monitor, null, tint = MaterialTheme.colorScheme.primary)
    Spacer(Modifier.width(16.dp))
    Column {
      Text(title, style = MaterialTheme.typography.titleMedium)
      if (subtitle.isNotEmpty()) Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
  }
}

// ---------- Transfers ----------

@Composable
fun TransfersCard(transfers: List<Transfer>, onCancel: (String) -> Unit) {
  val visible = transfers.filter { it.purpose == "files" && (it.active || System.currentTimeMillis() > 0) }.take(3)
  if (visible.none { it.active }) return
  Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
    Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
      visible.filter { it.active }.forEach { t ->
        Column {
          Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
              (if (t.outgoing) "↑ " else "↓ ") + (if (t.files.size == 1) t.files[0].name else stringResource(R.string.transfer_files, t.files.size)),
              style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f), maxLines = 1,
            )
            TextButton(onClick = { onCancel(t.id) }) { Text(stringResource(R.string.cancel)) }
          }
          LinearProgressIndicator(progress = { t.progress }, modifier = Modifier.fillMaxWidth())
        }
      }
    }
  }
}
