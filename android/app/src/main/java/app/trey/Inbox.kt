package app.trey

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteConstraintException
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Environment
import android.os.StatFs
import android.provider.MediaStore
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import android.webkit.MimeTypeMap
import app.trey.core.FinalFailure
import app.trey.core.Put
import app.trey.core.Receive
import app.trey.core.Sink
import java.io.FileOutputStream
import java.io.IOException
import java.text.Normalizer

private const val SPARE = 50L shl 20
private val NUMBERS = Regex("""( \(\d+\))+$""")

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

    // MediaStore looks on disk for a free name: two files at once would get the same one, and even the same row.
    // Names that differ in more than signs, accents and " (1)" cannot meet and need not wait for each other.
    private val naming = Array(16) { Any() }

    private fun naming(put: Put): Any {
        val stem = fitName(put.name).substringBeforeLast('.').replace(NUMBERS, "")
        // Up and down again: "ß" and "ss" are one name on the phone's disk.
        val plain = Normalizer.normalize(stem, Normalizer.Form.NFD).filter(Char::isLetterOrDigit).uppercase().lowercase()
        return naming[plain.hashCode() and 15]
    }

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
            val (uri, descriptor) = row?.let { it to open(it) } ?: synchronized(naming(put)) {
                val new = insert(put, mime).also { store.partial(put.id, it.toString()) }
                new to open(new)
            }
            val out = FileOutputStream(descriptor.fileDescriptor)
            try {
                out.channel.position(offset)
                arrival.started(put, mime, offset)
            } catch (e: Exception) {
                runCatching { descriptor.close() }
                drop(put.id)
                throw e
            }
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
            val shown = try {
                val inode = Os.fstat(out.fd).st_ino
                close()
                // The owner cancelled while the last bytes were on their way.
                if (store.cancelled(put.id, put.batch?.id)) throw IOException("cancelled")
                synchronized(naming(put)) { show(uri, inode) }
            } catch (e: Exception) {
                fail("unwritable", e)
            }
            over = true
            val where = shown.folder + shown.name
            store.finish(put.id, where)
            arrival.saved(put, mime, shown.uri, shown.name)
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

    private class Row(val uri: Uri, val folder: String, val name: String, val path: String)

    /** The row [uri], or those of the collection [uri] that fit [which]. */
    private fun rows(uri: Uri, which: String? = null, vararg args: String): List<Row> {
        val columns = arrayOf("_id", "relative_path", "_display_name", "_data")
        return resolver.query(uri, columns, which, args, null)?.use {
            buildList {
                while (it.moveToNext()) {
                    val row = if (which == null) uri else ContentUris.withAppendedId(uri, it.getLong(0))
                    add(Row(row, it.getString(1).orEmpty(), it.getString(2), it.getString(3).orEmpty()))
                }
            }
        }.orEmpty()
    }

    /** Ends the pending state: the file, known by its [inode], gets its name and everybody may see it. */
    private fun show(uri: Uri, inode: Long): Row {
        try {
            resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
        } catch (e: SQLiteConstraintException) {
            // Somebody deleted a file without telling MediaStore, and its row is in the way of the name MediaStore just gave ours,
            // which can be "photo (3).jpg". Our file lies in its place by now, so the old row is right again.
            val mine = rows(uri).firstOrNull() ?: throw e
            val alike = mine.name.substringBeforeLast('.') + "%"
            val old = rows(ContentUris.removeId(uri), "relative_path = ? AND _display_name LIKE ?", mine.folder, alike)
                .firstOrNull { runCatching { Os.stat(it.path).st_ino }.getOrNull() == inode } ?: throw e
            delete(uri)
            MediaScannerConnection.scanFile(context, arrayOf(old.path), null, null)
            return old
        }
        return rows(uri).firstOrNull() ?: throw IOException("row is gone")
    }

    private fun open(uri: Uri) = resolver.openFileDescriptor(uri, "rw") ?: throw IOException("no descriptor")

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
