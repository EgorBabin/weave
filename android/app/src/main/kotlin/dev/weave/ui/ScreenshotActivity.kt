package dev.weave.ui

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.MediaStore
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.Share
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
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
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import dev.weave.R
import dev.weave.ui.theme.WeaveTheme
import java.io.File

/** Shows a PC screenshot full screen (pinch to zoom) with Save and Share. */
class ScreenshotActivity : ComponentActivity() {
  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    enableEdgeToEdge()
    val file = intent.getStringExtra(EXTRA_PATH)?.let(::File)?.takeIf { it.exists() } ?: run { finish(); return }
    val bitmap = BitmapFactory.decodeFile(file.path)?.asImageBitmap() ?: run { finish(); return }

    setContent {
      WeaveTheme {
        var scale by remember { mutableFloatStateOf(1f) }
        var offset by remember { mutableStateOf(Offset.Zero) }
        val state = rememberTransformableState { zoom, pan, _ ->
          scale = (scale * zoom).coerceIn(1f, 6f)
          offset = if (scale == 1f) Offset.Zero else offset + pan
        }
        Box(Modifier.fillMaxSize().background(Color.Black)) {
          Image(
            bitmap, contentDescription = null, contentScale = ContentScale.Fit,
            modifier = Modifier.fillMaxSize().transformable(state).graphicsLayer {
              scaleX = scale; scaleY = scale; translationX = offset.x; translationY = offset.y
            },
          )
          Row(
            Modifier.align(Alignment.BottomCenter).fillMaxWidth().navigationBarsPadding().padding(20.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterHorizontally),
          ) {
            FilledTonalButton(onClick = { save(file) }) {
              Icon(Icons.Outlined.Download, null)
              Text(stringResource(R.string.save), Modifier.padding(start = 8.dp))
            }
            FilledTonalButton(onClick = { share(file) }) {
              Icon(Icons.Outlined.Share, null)
              Text(stringResource(R.string.share), Modifier.padding(start = 8.dp))
            }
          }
        }
      }
    }
  }

  private fun save(file: File) {
    val ok = runCatching {
      if (Build.VERSION.SDK_INT >= 29) {
        val values = ContentValues().apply {
          put(MediaStore.Images.Media.DISPLAY_NAME, file.name)
          put(MediaStore.Images.Media.MIME_TYPE, "image/png")
          put(MediaStore.Images.Media.RELATIVE_PATH, "${Environment.DIRECTORY_PICTURES}/Weave")
        }
        val uri = contentResolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values)!!
        contentResolver.openOutputStream(uri)!!.use { out -> file.inputStream().use { it.copyTo(out) } }
      } else {
        @Suppress("DEPRECATION")
        val dir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES), "Weave").apply { mkdirs() }
        file.copyTo(File(dir, file.name), overwrite = true)
      }
    }.isSuccess
    Toast.makeText(this, if (ok) R.string.screenshot_saved else R.string.screenshot_save_failed, Toast.LENGTH_SHORT).show()
  }

  private fun share(file: File) {
    val uri = FileProvider.getUriForFile(this, "$packageName.files", file)
    startActivity(
      Intent.createChooser(
        Intent(Intent.ACTION_SEND).setType("image/png").putExtra(Intent.EXTRA_STREAM, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION),
        null,
      ),
    )
  }

  companion object {
    private const val EXTRA_PATH = "path"

    fun open(context: Context, file: File) =
      context.startActivity(Intent(context, ScreenshotActivity::class.java).putExtra(EXTRA_PATH, file.path).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
  }
}
