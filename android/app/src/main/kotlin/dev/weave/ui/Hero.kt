package dev.weave.ui

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.KeyboardArrowRight
import androidx.compose.material.icons.outlined.DesktopWindows
import androidx.compose.material.icons.outlined.ExpandMore
import androidx.compose.material.icons.outlined.Monitor
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material.icons.outlined.Tab
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import dev.weave.R
import dev.weave.net.ConnState
import dev.weave.net.PcStatus
import dev.weave.protocol.MonitorInfo
import dev.weave.protocol.WindowInfo
import dev.weave.ui.theme.IdleBrush
import dev.weave.ui.theme.LiveBrush

/**
 * The laptop + phone scene. When connected, three dots travel between the devices.
 */
@Composable
fun DeviceScene(live: Boolean, modifier: Modifier = Modifier) {
  val t = rememberInfiniteTransition(label = "link")
  val phase by t.animateFloat(0f, 1f, infiniteRepeatable(tween(1400, easing = LinearEasing), RepeatMode.Restart), label = "phase")
  Canvas(modifier) {
    val u = size.height / 100f // 100 units tall
    val white = Color.White
    val stroke = Stroke(width = 5.5f * u)

    // Laptop
    val lw = 104 * u; val lh = 66 * u
    val lx = size.width / 2 - 78 * u; val ly = 8 * u
    drawRoundRect(white, Offset(lx, ly), Size(lw, lh), CornerRadius(8 * u), style = stroke)
    drawRoundRect(white.copy(alpha = 0.18f), Offset(lx + 6 * u, ly + 6 * u), Size(lw - 12 * u, lh - 12 * u), CornerRadius(4 * u))
    drawRoundRect(white, Offset(lx - 12 * u, ly + lh + 8 * u), Size(lw + 24 * u, 9 * u), CornerRadius(4.5f * u))

    // Phone
    val pw = 38 * u; val ph = 70 * u
    val px = size.width / 2 + 52 * u; val py = 22 * u
    drawRoundRect(white, Offset(px, py), Size(pw, ph), CornerRadius(8 * u))
    drawRoundRect(Color.Black.copy(alpha = 0.18f), Offset(px + 4 * u, py + 8 * u), Size(pw - 8 * u, ph - 18 * u), CornerRadius(3 * u))

    // Link
    dots(start = Offset(lx + lw + 6 * u, py + ph / 2), end = Offset(px - 6 * u, py + ph / 2), u = u, phase = phase, live = live)
  }
}

private fun DrawScope.dots(start: Offset, end: Offset, u: Float, phase: Float, live: Boolean) {
  for (i in 0 until 3) {
    val f = (i + 1) / 4f
    val p = Offset(start.x + (end.x - start.x) * f, start.y + (end.y - start.y) * f)
    val alpha = if (live) (0.35f + 0.65f * (1f - ((phase - f + 1f) % 1f))).coerceIn(0.35f, 1f) else 0.35f
    drawCircle(Color.White.copy(alpha = alpha), radius = 3.2f * u, center = p)
  }
}

@Composable
fun EmptyHero(onAddPc: () -> Unit) {
  Surface(shape = RoundedCornerShape(30.dp), color = Color.Transparent, modifier = Modifier.fillMaxWidth()) {
    Column(
      Modifier.background(LiveBrush).padding(horizontal = 24.dp, vertical = 28.dp),
      horizontalAlignment = Alignment.CenterHorizontally,
    ) {
      DeviceScene(live = false, modifier = Modifier.fillMaxWidth().height(120.dp))
      Spacer(Modifier.height(20.dp))
      Text(stringResource(R.string.home_empty_title), style = MaterialTheme.typography.headlineSmall, color = Color.White,
        fontWeight = FontWeight.SemiBold)
      Spacer(Modifier.height(8.dp))
      Text(stringResource(R.string.home_empty_text), style = MaterialTheme.typography.bodyLarge,
        color = Color.White.copy(alpha = 0.9f), textAlign = TextAlign.Center)
      Spacer(Modifier.height(22.dp))
      Button(
        onClick = onAddPc,
        colors = androidx.compose.material3.ButtonDefaults.buttonColors(containerColor = Color.White, contentColor = Color(0xFFE2541F)),
      ) {
        Icon(Icons.Outlined.QrCodeScanner, null)
        Spacer(Modifier.width(8.dp))
        Text(stringResource(R.string.add_pc), fontWeight = FontWeight.SemiBold)
      }
    }
  }
}

@Composable
fun PcHero(status: PcStatus, onOpen: () -> Unit, onSwitch: () -> Unit) {
  val connected = status.state is ConnState.Connected
  Surface(shape = RoundedCornerShape(30.dp), color = Color.Transparent, modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(30.dp)).clickable(onClick = onOpen)) {
    Column(Modifier.background(if (connected) LiveBrush else IdleBrush).padding(horizontal = 22.dp, vertical = 24.dp)) {
      DeviceScene(live = connected, modifier = Modifier.fillMaxWidth().height(110.dp))
      Spacer(Modifier.height(18.dp))
      Row(
        Modifier.clip(RoundedCornerShape(12.dp)).clickable(onClick = onSwitch).padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
      ) {
        Text(status.pc.name, style = MaterialTheme.typography.headlineSmall, color = Color.White, fontWeight = FontWeight.SemiBold,
          maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
        Icon(Icons.Outlined.ExpandMore, stringResource(R.string.switch_pc), tint = Color.White.copy(alpha = 0.85f))
      }
      Spacer(Modifier.height(6.dp))
      Row(verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(8.dp).background(if (connected) Color.White else Color.White.copy(alpha = 0.5f), CircleShape))
        Spacer(Modifier.width(8.dp))
        Text(stateText(status.state), color = Color.White.copy(alpha = 0.92f), style = MaterialTheme.typography.bodyMedium)
      }
    }
  }
}

/** Wide "PC screen" tile: watch and control a window or monitor. */
@Composable
fun RemoteCard(enabled: Boolean, onClick: () -> Unit) {
  Surface(
    shape = RoundedCornerShape(24.dp),
    color = MaterialTheme.colorScheme.surfaceContainerHigh,
    modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(24.dp)).clickable(enabled = enabled, onClick = onClick),
  ) {
    Row(Modifier.padding(18.dp), verticalAlignment = Alignment.CenterVertically) {
      Box(
        Modifier.size(48.dp).background(MaterialTheme.colorScheme.primaryContainer, RoundedCornerShape(14.dp)),
        contentAlignment = Alignment.Center,
      ) { Icon(Icons.Outlined.DesktopWindows, null, tint = MaterialTheme.colorScheme.primary) }
      Spacer(Modifier.width(16.dp))
      Column(Modifier.weight(1f)) {
        Text(stringResource(R.string.remote_title), style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
        Text(stringResource(R.string.remote_subtitle), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
      }
      Icon(Icons.AutoMirrored.Outlined.KeyboardArrowRight, null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
    }
  }
}

sealed interface RemoteTargetsUi {
  data object Hidden : RemoteTargetsUi
  data object Loading : RemoteTargetsUi
  data class Ready(val windows: List<WindowInfo>, val monitors: List<MonitorInfo>) : RemoteTargetsUi
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSheet(state: RemoteTargetsUi, onPick: (String, String) -> Unit, onDismiss: () -> Unit) {
  if (state == RemoteTargetsUi.Hidden) return
  ModalBottomSheet(onDismissRequest = onDismiss) {
    Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 24.dp)) {
      Text(stringResource(R.string.remote_title), style = MaterialTheme.typography.headlineSmall)
      Text(stringResource(R.string.remote_pick), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
      Spacer(Modifier.height(12.dp))
      when (state) {
        RemoteTargetsUi.Loading -> Box(Modifier.fillMaxWidth().padding(24.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        is RemoteTargetsUi.Ready -> LazyColumn(verticalArrangement = Arrangement.spacedBy(2.dp)) {
          items(state.monitors, key = { "m" + it.id }) { m ->
            TargetRow(Icons.Outlined.Monitor, m.name, "${m.width} × ${m.height}") { onPick("monitor:" + m.id, m.name) }
          }
          items(state.windows, key = { "w" + it.id }) { w ->
            TargetRow(Icons.Outlined.Tab, w.title, w.app) { onPick("window:" + w.id, w.title) }
          }
        }
        RemoteTargetsUi.Hidden -> Unit
      }
    }
  }
}

@Composable
private fun TargetRow(icon: androidx.compose.ui.graphics.vector.ImageVector, title: String, subtitle: String, onClick: () -> Unit) {
  Row(
    Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).clickable(onClick = onClick).padding(vertical = 12.dp, horizontal = 4.dp),
    verticalAlignment = Alignment.CenterVertically,
  ) {
    Icon(icon, null, tint = MaterialTheme.colorScheme.primary)
    Spacer(Modifier.width(16.dp))
    Column(Modifier.weight(1f)) {
      Text(title, style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
      Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
  }
}
