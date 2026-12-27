package app.trey

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.os.StatFs
import android.provider.MediaStore
import android.system.ErrnoException
import android.system.OsConstants
import android.webkit.MimeTypeMap
import app.trey.core.FinalFailure
import app.trey.core.Put
import app.trey.core.Receive
import app.trey.core.Sink
import java.io.FileOutputStream
import java.io.IOException

private const val SPARE = 50L shl 20

// The pending prefix and " (1)" MediaStore adds must still fit in 255 bytes.
private const val MAX_NAME_BYTES = 220

fun fitName(name: String, limit: Int = MAX_NAME_BYTES): String {
    fun bytes(s: String) = s.toByteArray(Charsets.UTF_8).size
    if (bytes(name) <= limit) return name
    val dot = name.lastIndexOf('.')
    val ext = if (dot > 0 && name.length - dot <= 20) name.substring(dot) else ""
    var stem = name.dropLast(ext.length)
    while (stem.isNotEmpty() && bytes(stem + ext) > limit) stem = stem.substring(0, stem.offsetByCodePoints(stem.length, -1))
    return stem + ext
}

fun mimeOf(name: String): String =
    MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase())
        ?: "application/octet-stream"

/** What happens to a file from the laptop. */
interface Arrival {
    fun started(put: Put, mime: String, offset: Long)
    fun paused(id: String)
    fun saved(put: Put, mime: String, uri: Uri, name: String)
    fun broken(put: Put, mime: String, why: String)
}

/** Files from the laptop, written straight into MediaStore. */
class Inbox(private val context: Context, private val store: Store, private val arrival: Arrival) {
    private val resolver = context.contentResolver

    fun receive(put: Put): Receive {
        store.finished(put.id)?.let { return Receive.Saved(it) }
        if (store.cancelled(put.id, put.batch?.id)) return Receive.No("gone")
        val mime = mimeOf(put.name)
        var row = store.partial(put.id)?.let(Uri::parse)
        var offset = row?.let(::size) ?: -1L
        if (row != null && (offset < 0 || offset > put.size)) {
            delete(row)
            row = null
        }
        if (row == null) offset = 0
        val free = runCatching { StatFs(Environment.getExternalStorageDirectory().path).availableBytes }.getOrDefault(Long.MAX_VALUE)
        if (free - SPARE < put.size - offset) {
            arrival.broken(put, mime, "full")
            return Receive.No("full")
        }
        return try {
            val uri = row ?: insert(put, mime).also { store.partial(put.id, it.toString()) }
            val descriptor = resolver.openFileDescriptor(uri, "rw") ?: throw IOException("no descriptor")
            val out = FileOutputStream(descriptor.fileDescriptor)
            out.channel.position(offset)
            arrival.started(put, mime, offset)
            Receive.Go(offset, sink(put, mime, uri, out) { descriptor.close() })
        } catch (e: Exception) {
            arrival.broken(put, mime, "unwritable")
            Receive.No("unwritable")
        }
    }

    private fun sink(put: Put, mime: String, uri: Uri, out: FileOutputStream, close: () -> Unit) = object : Sink {
        private var over = false

        private fun fail(why: String, cause: Throwable): Nothing {
            over = true
            runCatching { close() }
            drop(put.id)
            arrival.broken(put, mime, why)
            throw FinalFailure(why, cause)
        }

        override fun write(buffer: ByteArray, count: Int) {
            if (over) return
            try {
                out.write(buffer, 0, count)
            } catch (e: IOException) {
                fail(if ((e.cause as? ErrnoException)?.errno == OsConstants.ENOSPC) "full" else "unwritable", e)
            }
        }

        override fun finish(): String {
            val name: String
            val where: String
            try {
                close()
                // The owner cancelled while the last bytes were on their way.
                if (store.cancelled(put.id, put.batch?.id)) throw IOException("cancelled")
                resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
                val columns = arrayOf(MediaStore.MediaColumns.DISPLAY_NAME, MediaStore.MediaColumns.RELATIVE_PATH)
                val found = resolver.query(uri, columns, null, null, null)?.use {
                    if (it.moveToFirst()) it.getString(0) to it.getString(1) else null
                } ?: throw IOException("row is gone")
                name = found.first
                where = found.second.orEmpty() + name
            } catch (e: Exception) {
                fail("unwritable", e)
            }
            over = true
            store.finish(put.id, where)
            arrival.saved(put, mime, uri, name)
            return where
        }

        override fun pause() {
            if (over) return
            over = true
            runCatching { close() }
            // Cancelled just while this file began: nobody comes back for it.
            if (store.cancelled(put.id, put.batch?.id)) drop(put.id)
            arrival.paused(put.id)
        }
    }

    private fun insert(put: Put, mime: String): Uri {
        val dir = put.dir.split('/').filter { it.isNotEmpty() }.joinToString("/") { fitName(it) }
        val (collection, folder) = when {
            dir.isNotEmpty() -> MediaStore.Downloads.EXTERNAL_CONTENT_URI to "Download/Trey/$dir"
            mime.startsWith("image/") -> MediaStore.Images.Media.EXTERNAL_CONTENT_URI to "Pictures/Trey"
            mime.startsWith("video/") -> MediaStore.Video.Media.EXTERNAL_CONTENT_URI to "Movies/Trey"
            mime.startsWith("audio/") -> MediaStore.Audio.Media.EXTERNAL_CONTENT_URI to "Music/Trey"
            else -> MediaStore.Downloads.EXTERNAL_CONTENT_URI to "Download/Trey"
        }
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, fitName(put.name))
            put(MediaStore.MediaColumns.MIME_TYPE, mime)
            put(MediaStore.MediaColumns.RELATIVE_PATH, "$folder/")
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        return resolver.insert(collection, values) ?: throw IOException("insert refused")
    }

    /** -1 when the row no longer exists. */
    private fun size(uri: Uri): Long =
        runCatching { resolver.openFileDescriptor(uri, "r")?.use { it.statSize } }.getOrNull() ?: -1

    private fun delete(uri: Uri) {
        runCatching { resolver.delete(uri, null, null) }
    }

    /** Removes what arrived of an unfinished file. */
    fun drop(id: String) {
        val uri = store.partial(id) ?: return
        store.partial(id, null)
        delete(Uri.parse(uri))
    }
}
