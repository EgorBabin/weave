package dev.weave.ui

import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Parcelable
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.lifecycleScope
import dev.weave.R
import dev.weave.WeaveApp
import dev.weave.feature.ClipboardFeature
import dev.weave.ui.theme.WeaveTheme
import kotlinx.coroutines.launch

/**
 * Share-sheet targets:
 *  • "Weave: to PC clipboard" (alias ShareToClipboard) — text, links, small images;
 *  • "Weave: send to PC" (alias ShareFiles) — any files.
 * For files it stays on screen until the transfer finishes: the read grant on shared URIs lives only as
 * long as this activity does.
 */
class ShareActivity : ComponentActivity() {
  private val app get() = application as WeaveApp

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    val pc = app.targetPc()
    if (pc == null) {
      toast(R.string.share_no_pc)
      finish()
      return
    }
    val toClipboard = componentName.className.endsWith("ShareToClipboard")
    val text = intent.getStringExtra(Intent.EXTRA_TEXT)
    val uris = streams(intent)

    if (toClipboard || (uris.isEmpty() && text != null)) {
      lifecycleScope.launch {
        val result = when {
          text != null -> app.clipboard.sendText(text, pc.pc.id)
          uris.isNotEmpty() -> app.clipboard.sendImage(uris.first(), pc.pc.id)
          else -> ClipboardFeature.SendResult.Empty
        }
        toast(clipboardMessage(result))
        finish()
      }
      return
    }
    if (uris.isEmpty()) {
      finish()
      return
    }

    val id = app.files.send(pc, uris)
    setContent {
      WeaveTheme {
        val transfers by app.files.transfers.collectAsState()
        val t = transfers.firstOrNull { it.id == id }
        LaunchedEffect(t?.active) {
          if (t != null && !t.active) {
            toast(if (t.state == dev.weave.feature.Transfer.State.Done) R.string.share_sent else R.string.share_failed)
            finish()
          }
        }
        Surface(shape = RoundedCornerShape(28.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
          Column(Modifier.padding(24.dp).fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(stringResource(R.string.transfer_sending, pc.pc.name), style = MaterialTheme.typography.titleMedium)
            Text(
              if (uris.size == 1) t?.files?.firstOrNull()?.name.orEmpty() else stringResource(R.string.transfer_files, uris.size),
              color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            LinearProgressIndicator(progress = { t?.progress ?: 0f }, modifier = Modifier.fillMaxWidth())
            Row {
              Spacer(Modifier.weight(1f))
              TextButton(onClick = { app.files.cancel(id); finish() }) { Text(stringResource(R.string.cancel)) }
            }
          }
        }
      }
    }
  }

  private fun streams(intent: Intent): List<Uri> = when (intent.action) {
    Intent.ACTION_SEND -> listOfNotNull(parcelable<Uri>(intent, Intent.EXTRA_STREAM))
    Intent.ACTION_SEND_MULTIPLE -> parcelableList(intent, Intent.EXTRA_STREAM)
    else -> emptyList()
  }

  @Suppress("DEPRECATION")
  private inline fun <reified T : Parcelable> parcelable(i: Intent, key: String): T? =
    if (Build.VERSION.SDK_INT >= 33) i.getParcelableExtra(key, T::class.java) else i.getParcelableExtra(key)

  @Suppress("DEPRECATION")
  private inline fun <reified T : Parcelable> parcelableList(i: Intent, key: String): List<T> =
    (if (Build.VERSION.SDK_INT >= 33) i.getParcelableArrayListExtra(key, T::class.java) else i.getParcelableArrayListExtra(key)).orEmpty()

  private fun toast(res: Int) = Toast.makeText(this, res, Toast.LENGTH_SHORT).show()
}

fun clipboardMessage(result: ClipboardFeature.SendResult): Int = when (result) {
  ClipboardFeature.SendResult.Sent -> R.string.clip_sent
  ClipboardFeature.SendResult.Empty -> R.string.clip_empty
  ClipboardFeature.SendResult.AlreadyThere -> R.string.clip_already
  ClipboardFeature.SendResult.TooLarge -> R.string.clip_too_large
  ClipboardFeature.SendResult.NoPc -> R.string.share_no_pc
}
