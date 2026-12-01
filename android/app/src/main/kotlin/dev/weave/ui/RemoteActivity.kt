package dev.weave.ui

import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.view.WindowManager
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.KeyboardReturn
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.Keyboard
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.lifecycleScope
import dev.weave.R
import dev.weave.WeaveApp
import dev.weave.net.ConnectionManager
import dev.weave.ui.theme.WeaveTheme
import kotlin.math.abs
import kotlin.math.min
import kotlinx.coroutines.launch

/**
 * Live view of a PC window or monitor. One finger: tap = click, long press = right click,
 * vertical drag = scroll. Two fingers: zoom and pan the picture.
 */
class RemoteActivity : ComponentActivity() {
  private val app get() = application as WeaveApp

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    enableEdgeToEdge()
    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    val target = intent.getStringExtra(EXTRA_TARGET) ?: run { finish(); return }
    val title = intent.getStringExtra(EXTRA_TITLE).orEmpty()
    val conn = app.targetPc() ?: run { finish(); return }

    lifecycleScope.launch {
      runCatching { app.remote.start(conn, target, (resources.displayMetrics.heightPixels * 1.25).toInt().coerceIn(960, 2400)) }
        .onFailure { e ->
          val denied = (e as? ConnectionManager.RequestError)?.error?.code == "denied"
          Toast.makeText(this@RemoteActivity, if (denied) R.string.remote_denied else R.string.remote_failed, Toast.LENGTH_LONG).show()
          finish()
        }
    }

    setContent {
      WeaveTheme(darkTheme = true) {
        val frame by app.remote.frame.collectAsState()
        val session by app.remote.session.collectAsState()
        var showKeyboard by remember { mutableStateOf(false) }
        var scale by remember { mutableFloatStateOf(1f) }
        var offset by remember { mutableStateOf(Offset.Zero) }
        var box by remember { mutableStateOf(IntSize.Zero) }
        val control = session?.started?.control == true

        Box(Modifier.fillMaxSize().background(Color.Black)) {
          val bmp = frame
          if (bmp == null) {
            Column(Modifier.align(Alignment.Center), horizontalAlignment = Alignment.CenterHorizontally) {
              CircularProgressIndicator()
              Spacer(Modifier.size(16.dp))
              Text(stringResource(R.string.remote_connecting), color = Color.White)
            }
          } else {
            // Maps a touch point to 0..1 coordinates of the streamed picture (ContentScale.Fit + our zoom/pan).
            fun normalize(p: Offset): Pair<Double, Double>? {
              val fit = min(box.width / bmp.width.toFloat(), box.height / bmp.height.toFloat())
              val w = bmp.width * fit * scale
              val h = bmp.height * fit * scale
              val left = (box.width - w) / 2 + offset.x
              val top = (box.height - h) / 2 + offset.y
              val x = (p.x - left) / w
              val y = (p.y - top) / h
              return if (x in 0f..1f && y in 0f..1f) x.toDouble() to y.toDouble() else null
            }
            var scrollAcc = 0f
            Image(
              bmp.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Fit,
              modifier = Modifier
                .fillMaxSize()
                .onSizeChanged { box = it }
                .pointerInput(control) {
                  detectTapGestures(
                    onTap = { p -> normalize(p)?.let { (x, y) -> app.remote.input("tap", x, y) } },
                    onLongPress = { p -> normalize(p)?.let { (x, y) -> app.remote.input("rightTap", x, y) } },
                  )
                }
                .pointerInput(control) {
                  detectTransformGestures { centroid, pan, zoom, _ ->
                    if (zoom != 1f || scale > 1f) {
                      scale = (scale * zoom).coerceIn(1f, 5f)
                      offset = if (scale == 1f) Offset.Zero else offset + pan
                    } else {
                      // Unzoomed one-finger drag scrolls the PC (one wheel notch per ~40 px).
                      scrollAcc += pan.y
                      if (abs(scrollAcc) > 40f) {
                        normalize(centroid)?.let { (x, y) -> app.remote.input("scroll", x, y, dy = (scrollAcc / 40f).toInt()) }
                        scrollAcc = 0f
                      }
                    }
                  }
                }
                .graphicsLayer { scaleX = scale; scaleY = scale; translationX = offset.x; translationY = offset.y },
            )
          }

          // Top bar
          Row(
            Modifier.fillMaxWidth().statusBarsPadding().padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
          ) {
            Surface(shape = CircleShape, color = Color(0xAA000000)) {
              Text(
                title + if (session != null && !control) " · " + stringResource(R.string.remote_view_only) else "",
                color = Color.White, modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp), maxLines = 1,
              )
            }
            Spacer(Modifier.weight(1f))
            if (control) {
              FilledIconButton(onClick = { showKeyboard = true }, colors = IconButtonDefaults.filledIconButtonColors(containerColor = Color(0xAA000000))) {
                Icon(Icons.Outlined.Keyboard, stringResource(R.string.remote_type), tint = Color.White)
              }
            }
            FilledIconButton(onClick = { finish() }, colors = IconButtonDefaults.filledIconButtonColors(containerColor = Color(0xAA000000))) {
              Icon(Icons.Outlined.Close, stringResource(R.string.close), tint = Color.White)
            }
          }
        }

        if (showKeyboard) TypeDialog(
          onSend = { text, enter ->
            if (text.isNotEmpty()) app.remote.input("text", text = text)
            if (enter) app.remote.input("key", key = "enter")
          },
          onKey = { app.remote.input("key", key = it) },
          onDismiss = { showKeyboard = false },
        )
      }
    }
  }

  override fun onDestroy() {
    if (isFinishing) app.remote.stop()
    super.onDestroy()
  }

  companion object {
    private const val EXTRA_TARGET = "target"
    private const val EXTRA_TITLE = "title"

    fun open(context: Context, target: String, title: String) = context.startActivity(
      Intent(context, RemoteActivity::class.java).putExtra(EXTRA_TARGET, target).putExtra(EXTRA_TITLE, title),
    )
  }
}

@androidx.compose.runtime.Composable
private fun TypeDialog(onSend: (String, Boolean) -> Unit, onKey: (String) -> Unit, onDismiss: () -> Unit) {
  var text by remember { mutableStateOf("") }
  AlertDialog(
    onDismissRequest = onDismiss,
    title = { Text(stringResource(R.string.remote_type)) },
    text = {
      Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(value = text, onValueChange = { text = it }, modifier = Modifier.fillMaxWidth(), minLines = 2)
        Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
          TextButton(onClick = { onKey("backspace") }) { Text("⌫") }
          TextButton(onClick = { onKey("tab") }) { Text("Tab") }
          TextButton(onClick = { onKey("escape") }) { Text("Esc") }
        }
      }
    },
    confirmButton = {
      Row {
        TextButton(onClick = { onSend(text, false); text = "" }) { Text(stringResource(R.string.remote_send)) }
        TextButton(onClick = { onSend(text, true); text = "" }) {
          Icon(Icons.AutoMirrored.Outlined.KeyboardReturn, null)
          Spacer(Modifier.width(4.dp))
          Text(stringResource(R.string.remote_send_enter))
        }
      }
    },
    dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.close)) } },
  )
}
