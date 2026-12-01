package dev.weave.feature

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.os.Build
import android.os.PersistableBundle
import android.util.Base64
import androidx.core.content.FileProvider
import dev.weave.WeaveApp
import dev.weave.net.ConnectionManager
import dev.weave.protocol.Capabilities
import dev.weave.protocol.ClipboardSetBody
import dev.weave.protocol.FeatureTypes
import dev.weave.protocol.bodyAs
import dev.weave.protocol.toHex
import java.io.File
import java.security.MessageDigest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * Clipboard sync (PROTOCOL.md §7). PC → phone is automatic: Android lets background apps *write* the
 * clipboard. Phone → PC needs our window to have focus (Android 10+ blocks background reads), so it runs
 * from the in-app button, the Quick Settings tile or the share sheet.
 */
class ClipboardFeature(private val app: WeaveApp, private val connections: ConnectionManager) {
  enum class SendResult { Sent, Empty, AlreadyThere, TooLarge, NoPc }

  private val cm = app.getSystemService(ClipboardManager::class.java)
  @Volatile private var lastAppliedHash: String? = null

  init {
    connections.addCapability(Capabilities.CLIPBOARD)
    connections.registerHandler(FeatureTypes.CLIPBOARD_SET) { _, env -> apply(env.bodyAs()) }
  }

  private suspend fun apply(b: ClipboardSetBody) = withContext(Dispatchers.Main) {
    val clip = when (b.kind) {
      "text" -> ClipData.newPlainText("Weave", b.text ?: return@withContext)
      "image" -> {
        val bytes = Base64.decode(b.data ?: return@withContext, Base64.DEFAULT)
        val dir = File(app.cacheDir, "clip").apply { mkdirs() }
        dir.listFiles()?.forEach { it.delete() }
        val ext = if (b.mime == "image/jpeg") "jpg" else "png"
        val file = File(dir, "clipboard-${System.currentTimeMillis()}.$ext").apply { writeBytes(bytes) }
        val uri = FileProvider.getUriForFile(app, "${app.packageName}.files", file)
        ClipData.newUri(app.contentResolver, "Weave", uri)
      }
      else -> return@withContext
    }
    if (b.sensitive) {
      clip.description.extras = PersistableBundle().apply {
        putBoolean(if (Build.VERSION.SDK_INT >= 33) ClipDescription.EXTRA_IS_SENSITIVE else "android.content.extra.IS_SENSITIVE", true)
      }
    }
    lastAppliedHash = b.hash
    cm.setPrimaryClip(clip)
  }

  /** Reads the clipboard and sends it to the PC. Call only while one of our windows has input focus. */
  suspend fun sendCurrent(primaryId: String?): SendResult {
    val conn = connections.target(primaryId)?.takeIf { it.supports(Capabilities.CLIPBOARD) } ?: return SendResult.NoPc
    val clip = cm.primaryClip ?: return SendResult.Empty
    if (clip.itemCount == 0) return SendResult.Empty
    val item = clip.getItemAt(0)
    val sensitive = clip.description.extras?.let {
      it.getBoolean("android.content.extra.IS_SENSITIVE") ||
        (Build.VERSION.SDK_INT >= 33 && it.getBoolean(ClipDescription.EXTRA_IS_SENSITIVE))
    } ?: false

    val body = withContext(Dispatchers.IO) {
      val uri = item.uri
      val mime = uri?.let { app.contentResolver.getType(it) }
      if (uri != null && mime?.startsWith("image/") == true) {
        val bytes = app.contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: return@withContext null
        if (bytes.size > MAX_IMAGE_BYTES) return@withContext ClipboardSetBody("too_large", hash = "")
        ClipboardSetBody("image", mime = mime, data = Base64.encodeToString(bytes, Base64.NO_WRAP), hash = sha256(bytes), sensitive = sensitive)
      } else {
        val text = item.coerceToText(app)?.toString()?.takeIf { it.isNotEmpty() } ?: return@withContext null
        ClipboardSetBody("text", text = text, hash = sha256(text.toByteArray()), sensitive = sensitive)
      }
    } ?: return SendResult.Empty
    if (body.kind == "too_large") return SendResult.TooLarge
    if (body.hash == lastAppliedHash) return SendResult.AlreadyThere // it came from the PC in the first place
    return if (conn.send(FeatureTypes.CLIPBOARD_SET, body)) SendResult.Sent else SendResult.NoPc
  }

  /** Sends shared text directly (share sheet), without touching the phone clipboard. */
  fun sendText(text: String, primaryId: String?): SendResult {
    val conn = connections.target(primaryId)?.takeIf { it.supports(Capabilities.CLIPBOARD) } ?: return SendResult.NoPc
    val ok = conn.send(FeatureTypes.CLIPBOARD_SET, ClipboardSetBody("text", text = text, hash = sha256(text.toByteArray())))
    return if (ok) SendResult.Sent else SendResult.NoPc
  }

  /** Sends a shared image to the PC clipboard. */
  suspend fun sendImage(uri: android.net.Uri, primaryId: String?): SendResult {
    val conn = connections.target(primaryId)?.takeIf { it.supports(Capabilities.CLIPBOARD) } ?: return SendResult.NoPc
    val mime = app.contentResolver.getType(uri) ?: "image/png"
    val bytes = withContext(Dispatchers.IO) { app.contentResolver.openInputStream(uri)?.use { it.readBytes() } } ?: return SendResult.Empty
    if (bytes.size > MAX_IMAGE_BYTES) return SendResult.TooLarge
    val body = ClipboardSetBody("image", mime = mime, data = Base64.encodeToString(bytes, Base64.NO_WRAP), hash = sha256(bytes))
    return if (conn.send(FeatureTypes.CLIPBOARD_SET, body)) SendResult.Sent else SendResult.NoPc
  }

  private fun sha256(bytes: ByteArray) = MessageDigest.getInstance("SHA-256").digest(bytes).toHex()

  private companion object {
    const val MAX_IMAGE_BYTES = 4 * 1024 * 1024
  }
}
