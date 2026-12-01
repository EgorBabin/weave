package dev.weave.feature

import android.Manifest
import android.annotation.SuppressLint
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.DownloadManager
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import dev.weave.R
import dev.weave.net.ConnectionManager
import dev.weave.net.PcConnection
import dev.weave.protocol.BinaryFrame
import dev.weave.protocol.Capabilities
import dev.weave.protocol.FeatureTypes
import dev.weave.protocol.FileCancelBody
import dev.weave.protocol.FileDoneBody
import dev.weave.protocol.FileEndBody
import dev.weave.protocol.FileMeta
import dev.weave.protocol.FileOfferBody
import dev.weave.protocol.FileProgressBody
import dev.weave.protocol.FileRejectBody
import dev.weave.protocol.FileTransferRef
import dev.weave.protocol.bodyAs
import dev.weave.protocol.toHex
import java.io.File
import java.io.IOException
import java.io.OutputStream
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout

data class Transfer(
  val id: String,
  val outgoing: Boolean,
  val pcName: String,
  val purpose: String,
  val files: List<FileMeta>,
  val bytes: Long = 0,
  val state: State = State.Waiting,
  val error: String? = null,
  val saved: List<Uri> = emptyList(),
) {
  enum class State { Waiting, Running, Done, Failed, Cancelled }

  val total: Long get() = files.sumOf { it.size }
  val progress: Float get() = if (total == 0L) (if (state == State.Done) 1f else 0f) else bytes.toFloat() / total
  val active: Boolean get() = state == State.Waiting || state == State.Running
}

/** File transfer (PROTOCOL.md §6). Received files go to Download/Weave; screenshots to the cache. */
class FileFeature(
  private val context: Context,
  private val connections: ConnectionManager,
  private val scope: CoroutineScope,
) {
  private val _transfers = MutableStateFlow<List<Transfer>>(emptyList())
  private val _screenshots = MutableSharedFlow<Pair<String?, File>>(extraBufferCapacity = 4)
  private val outgoing = ConcurrentHashMap<String, Out>()
  private val incoming = ConcurrentHashMap<String, In>()
  private val notifications = NotificationManagerCompat.from(context)

  /** Recent transfers, newest first (UI). */
  val transfers: StateFlow<List<Transfer>> = _transfers.asStateFlow()

  /** Completed screenshots: (request id, PNG file). */
  val screenshots: SharedFlow<Pair<String?, File>> = _screenshots

  private class Out(val conn: PcConnection) {
    val accepted = CompletableDeferred<Boolean>()
    val done = CompletableDeferred<FileDoneBody>()
    var job: Job? = null
  }

  private inner class In(val conn: PcConnection, val offer: FileOfferBody, val replyTo: String?) {
    var index = -1
    var out: OutputStream? = null
    var target: Uri? = null
    var cacheFile: File? = null
    val hash: MessageDigest = MessageDigest.getInstance("SHA-256")
    var fileBytes = 0L
    var bytes = 0L
    var lastProgress = 0L
    val saved = mutableListOf<Uri>()
  }

  init {
    connections.addCapability(Capabilities.FILES)
    connections.registerHandler(FeatureTypes.FILE_OFFER) { c, e -> onOffer(c, e.bodyAs(), e.replyTo) }
    connections.registerHandler(FeatureTypes.FILE_ACCEPT) { _, e -> outgoing[e.bodyAs<FileTransferRef>().transferId]?.accepted?.complete(true) }
    connections.registerHandler(FeatureTypes.FILE_REJECT) { _, e -> outgoing[e.bodyAs<FileRejectBody>().transferId]?.accepted?.complete(false) }
    connections.registerHandler(FeatureTypes.FILE_DONE) { _, e -> e.bodyAs<FileDoneBody>().let { outgoing[it.transferId]?.done?.complete(it) } }
    connections.registerHandler(FeatureTypes.FILE_PROGRESS) { _, e ->
      val p = e.bodyAs<FileProgressBody>()
      if (outgoing.containsKey(p.transferId)) update(p.transferId) { it.copy(bytes = p.bytes.coerceAtMost(it.total)) }
    }
    connections.registerHandler(FeatureTypes.FILE_END) { _, e -> onEnd(e.bodyAs()) }
    connections.registerHandler(FeatureTypes.FILE_CANCEL) { _, e -> onRemoteCancel(e.bodyAs<FileCancelBody>().transferId) }
    connections.registerBinary(BinaryFrame.KIND_FILE_CHUNK) { _, data -> onChunk(data) }
    createChannel()
  }

  // ---------------- Outgoing ----------------

  fun send(conn: PcConnection, uris: List<Uri>): String {
    val metas = uris.map { describe(it) }
    val id = UUID.randomUUID().toString()
    val o = Out(conn)
    outgoing[id] = o
    put(Transfer(id, outgoing = true, pcName = conn.pc.name, purpose = "files", files = metas))
    o.job = scope.launch(Dispatchers.IO) { runOutgoing(id, o, uris, metas) }
    return id
  }

  fun cancel(id: String) {
    outgoing[id]?.let { o ->
      o.job?.cancel()
      o.conn.send(FeatureTypes.FILE_CANCEL, FileCancelBody(id, "cancelled"))
    }
    incoming.remove(id)?.let { t ->
      abort(t)
      t.conn.send(FeatureTypes.FILE_CANCEL, FileCancelBody(id, "cancelled"))
      update(id) { it.copy(state = Transfer.State.Cancelled) }
    }
  }

  private suspend fun runOutgoing(id: String, o: Out, uris: List<Uri>, metas: List<FileMeta>) {
    try {
      if (!o.conn.send(FeatureTypes.FILE_OFFER, FileOfferBody(id, metas))) throw IOException("not connected")
      if (!withTimeout(60_000) { o.accepted.await() }) throw IOException("rejected")
      update(id) { it.copy(state = Transfer.State.Running) }
      val buffer = ByteArray(BinaryFrame.MAX_PAYLOAD)
      uris.forEachIndexed { index, uri ->
        val hash = MessageDigest.getInstance("SHA-256")
        context.contentResolver.openInputStream(uri)?.use { input ->
          while (true) {
            val n = input.read(buffer)
            if (n < 0) break
            if (n == 0) continue
            hash.update(buffer, 0, n)
            // OkHttp queues writes in memory and kills the socket past 16 MiB: keep the queue short.
            while (o.conn.queueSize() > QUEUE_LIMIT) delay(10)
            if (!o.conn.sendBinary(BinaryFrame.encode(id, index, buffer, 0, n))) throw IOException("connection lost")
          }
        } ?: throw IOException("cannot read ${metas[index].name}")
        o.conn.send(FeatureTypes.FILE_END, FileEndBody(id, index, hash.digest().toHex()))
      }
      val done = withTimeout(120_000) { o.done.await() }
      update(id) { it.copy(state = if (done.ok) Transfer.State.Done else Transfer.State.Failed, error = done.reason, bytes = it.total) }
    } catch (e: kotlinx.coroutines.CancellationException) {
      update(id) { it.copy(state = Transfer.State.Cancelled) }
    } catch (e: Exception) {
      Log.w(TAG, "Send $id failed", e)
      o.conn.send(FeatureTypes.FILE_CANCEL, FileCancelBody(id, e.message))
      update(id) { it.copy(state = Transfer.State.Failed, error = e.message) }
    } finally {
      outgoing.remove(id)
    }
  }

  private fun describe(uri: Uri): FileMeta {
    var name = uri.lastPathSegment ?: "file"
    var size = -1L
    context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
      if (c.moveToFirst()) {
        c.getString(0)?.let { name = it }
        if (!c.isNull(1)) size = c.getLong(1)
      }
    }
    if (size < 0) size = context.contentResolver.openAssetFileDescriptor(uri, "r")?.use { it.length } ?: 0
    return FileMeta(name, size, context.contentResolver.getType(uri))
  }

  // ---------------- Incoming ----------------

  private fun onOffer(conn: PcConnection, offer: FileOfferBody, replyTo: String?) {
    incoming[offer.transferId] = In(conn, offer, replyTo)
    put(Transfer(offer.transferId, outgoing = false, pcName = conn.pc.name, purpose = offer.purpose, files = offer.files, state = Transfer.State.Running))
    conn.send(FeatureTypes.FILE_ACCEPT, FileTransferRef(offer.transferId)) // paired PCs are trusted
  }

  private fun onChunk(frame: ByteArray) {
    val chunk = BinaryFrame.decode(frame) ?: return
    val t = incoming[chunk.transferId] ?: return
    try {
      if (chunk.index != t.index) {
        if (chunk.index != t.index + 1 || chunk.index >= t.offer.files.size) return fail(t, "out_of_order")
        startFile(t, chunk.index)
      }
      t.out!!.write(chunk.payload, chunk.offset, chunk.length)
      t.hash.update(chunk.payload, chunk.offset, chunk.length)
      t.fileBytes += chunk.length
      t.bytes += chunk.length
      val now = System.currentTimeMillis()
      if (now - t.lastProgress > 500) {
        t.lastProgress = now
        update(t.offer.transferId) { it.copy(bytes = t.bytes) }
        t.conn.send(FeatureTypes.FILE_PROGRESS, FileProgressBody(t.offer.transferId, t.bytes))
      }
    } catch (e: IOException) {
      fail(t, "write_failed")
    }
  }

  private fun startFile(t: In, index: Int) {
    t.out?.close()
    t.index = index
    t.fileBytes = 0
    t.hash.reset()
    val meta = t.offer.files[index]
    if (t.offer.purpose == "screenshot") {
      val dir = File(context.cacheDir, "screenshots").apply { mkdirs() }
      val file = File(dir, safeName(meta.name))
      t.cacheFile = file
      t.out = file.outputStream().buffered(1 shl 16)
    } else {
      val uri = createDownload(safeName(meta.name), meta.mime)
      t.target = uri
      t.out = context.contentResolver.openOutputStream(uri)?.buffered(1 shl 16) ?: throw IOException("cannot open $uri")
    }
  }

  private fun onEnd(end: FileEndBody) {
    val t = incoming[end.transferId] ?: return
    try {
      if (end.index != t.index) { // empty file: no chunks
        if (end.index != t.index + 1) return fail(t, "out_of_order")
        startFile(t, end.index)
      }
      t.out?.close()
      t.out = null
      val meta = t.offer.files[end.index]
      if (t.fileBytes != meta.size || t.hash.digest().toHex() != end.sha256) return fail(t, "corrupt")
      t.target?.let { finishDownload(it); t.saved += it }
      if (end.index == t.offer.files.lastIndex) {
        incoming.remove(end.transferId)
        update(end.transferId) { it.copy(state = Transfer.State.Done, bytes = it.total, saved = t.saved.toList()) }
        t.conn.send(FeatureTypes.FILE_DONE, FileDoneBody(end.transferId, true))
        if (t.offer.purpose == "screenshot") t.cacheFile?.let { _screenshots.tryEmit(t.replyTo to it) }
      }
    } catch (e: IOException) {
      fail(t, "write_failed")
    }
  }

  private fun fail(t: In, reason: String) {
    incoming.remove(t.offer.transferId)
    abort(t)
    update(t.offer.transferId) { it.copy(state = Transfer.State.Failed, error = reason) }
    t.conn.send(FeatureTypes.FILE_DONE, FileDoneBody(t.offer.transferId, false, reason))
  }

  private fun abort(t: In) {
    runCatching { t.out?.close() }
    t.out = null
    t.target?.let { runCatching { context.contentResolver.delete(it, null, null) } }
    t.cacheFile?.delete()
  }

  private fun onRemoteCancel(id: String) {
    incoming.remove(id)?.let { abort(it); update(id) { t -> t.copy(state = Transfer.State.Cancelled) } }
    outgoing[id]?.job?.cancel()
  }

  // ---------------- Storage ----------------

  @SuppressLint("InlinedApi")
  private fun createDownload(name: String, mime: String?): Uri {
    if (Build.VERSION.SDK_INT >= 29) {
      val values = ContentValues().apply {
        put(MediaStore.Downloads.DISPLAY_NAME, name)
        put(MediaStore.Downloads.MIME_TYPE, mime ?: "application/octet-stream")
        put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/Weave")
        put(MediaStore.Downloads.IS_PENDING, 1)
      }
      return context.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
        ?: throw IOException("MediaStore insert failed")
    }
    // Android 8–9: public Downloads needs WRITE_EXTERNAL_STORAGE; without it use app storage.
    val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
    @Suppress("DEPRECATION")
    val base = if (granted) Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
    else context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS)!!
    val dir = File(base, "Weave").apply { mkdirs() }
    var file = File(dir, name)
    var i = 1
    while (file.exists()) file = File(dir, "${name.substringBeforeLast('.')} (${i++})" + name.substringAfterLast('.', "").let { if (it.isEmpty()) "" else ".$it" })
    return Uri.fromFile(file)
  }

  private fun finishDownload(uri: Uri) {
    if (Build.VERSION.SDK_INT >= 29 && uri.scheme == "content") {
      context.contentResolver.update(uri, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null)
    }
  }

  // ---------------- State & notifications ----------------

  private fun put(t: Transfer) {
    _transfers.update { (listOf(t) + it.filterNot { x -> x.id == t.id }).take(5) }
    notify(t)
  }

  private fun update(id: String, f: (Transfer) -> Transfer) {
    var changed: Transfer? = null
    _transfers.update { list -> list.map { if (it.id == id) f(it).also { n -> changed = n } else it } }
    changed?.let { notify(it) }
  }

  @SuppressLint("MissingPermission")
  private fun notify(t: Transfer) {
    if (t.purpose != "files" || !notifications.areNotificationsEnabled()) return
    val id = t.id.hashCode()
    val title = if (t.files.size == 1) t.files[0].name else context.getString(R.string.transfer_files, t.files.size)
    val b = NotificationCompat.Builder(context, CHANNEL)
      .setSmallIcon(if (t.outgoing) android.R.drawable.stat_sys_upload else android.R.drawable.stat_sys_download)
      .setContentTitle(title)
      .setOnlyAlertOnce(true)
      .setSilent(t.active)
    when (t.state) {
      Transfer.State.Waiting, Transfer.State.Running -> b
        .setContentText(context.getString(if (t.outgoing) R.string.transfer_sending else R.string.transfer_receiving, t.pcName))
        .setProgress(1000, (t.progress * 1000).toInt(), t.state == Transfer.State.Waiting)
        .setOngoing(true)
      Transfer.State.Done -> {
        b.setSmallIcon(if (t.outgoing) android.R.drawable.stat_sys_upload_done else android.R.drawable.stat_sys_download_done)
          .setContentText(context.getString(if (t.outgoing) R.string.transfer_sent else R.string.transfer_received, t.pcName))
          .setAutoCancel(true)
        if (!t.outgoing) b.setContentIntent(openIntent(t))
      }
      Transfer.State.Failed -> b.setContentText(context.getString(R.string.transfer_failed, t.error ?: "?")).setAutoCancel(true)
      Transfer.State.Cancelled -> { notifications.cancel(id); return }
    }
    notifications.notify(id, b.build())
  }

  private fun openIntent(t: Transfer): PendingIntent {
    val intent = t.saved.singleOrNull()?.let { uri ->
      Intent(Intent.ACTION_VIEW).setDataAndType(uri, t.files.firstOrNull()?.mime ?: "*/*").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    } ?: Intent(DownloadManager.ACTION_VIEW_DOWNLOADS)
    return PendingIntent.getActivity(context, t.id.hashCode(), intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE)
  }

  private fun createChannel() {
    if (Build.VERSION.SDK_INT < 26) return
    context.getSystemService(NotificationManager::class.java).createNotificationChannel(
      NotificationChannel(CHANNEL, context.getString(R.string.channel_transfers), NotificationManager.IMPORTANCE_LOW),
    )
  }

  private fun safeName(name: String): String =
    name.replace('\\', '/').substringAfterLast('/').replace(Regex("[\\u0000-\\u001f:*?\"<>|]"), "_").trim().trimStart('.').ifEmpty { "file" }

  private companion object {
    const val TAG = "WeaveFiles"
    const val CHANNEL = "transfers"
    const val QUEUE_LIMIT = 4L * 1024 * 1024
  }
}
