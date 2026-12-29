package app.trey

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.database.Cursor
import android.graphics.BitmapFactory
import android.media.ThumbnailUtils
import android.net.Uri
import android.os.Build
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.system.ErrnoException
import android.system.OsConstants
import android.util.Size
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import java.io.File
import java.io.IOException
import java.io.InputStream

private const val READ = Intent.FLAG_GRANT_READ_URI_PERMISSION

// Android keeps 512 lasting permissions for an app, 128 before 11, and silently drops the oldest.
private val MOST_PERSISTED = if (Build.VERSION.SDK_INT >= 30) 500 else 120

/** A thing taken over for sending. copy is its file in the outbox, persisted a permission to release later. */
class Taken(
    val uri: Uri?,
    val name: String,
    val mime: String,
    val size: Long,
    val mtime: Long,
    val copy: File? = null,
    val persisted: Boolean = false,
    val why: String? = null,
)

/** What keeps a shared thing readable after the sending app closed, Trey was killed or the phone restarted. */
class Outbox(private val context: Context) {
    private val resolver: ContentResolver = context.contentResolver
    private val root = File(context.filesDir, "outbox")

    /** [stream] was opened from [uri] while the grant was alive. [size] is -1 when the other app does not say. */
    class Pending(
        val uri: Uri,
        val name: String,
        val mime: String,
        val modified: Long,
        val size: Long,
        val stream: InputStream?,
        val direct: Taken?,
    )

    /** How many more uris may get a lasting permission. */
    fun room() = MOST_PERSISTED - resolver.persistedUriPermissions.size

    /** Cheap, and to be called for all uris first: holds on to each before copying starts. */
    fun hold(uri: Uri, mime: String?, allPhotos: Boolean, mayPersist: Boolean): Pending {
        var name: String? = null
        var modified = 0L
        var size = -1L
        runCatching {
            resolver.query(uri, null, null, null, null)?.use {
                if (it.moveToFirst()) {
                    val n = it.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (n >= 0) name = it.getString(n)
                    val s = it.getColumnIndex(OpenableColumns.SIZE)
                    if (s >= 0 && !it.isNull(s)) size = it.getLong(s)
                    modified = modifiedTime(it) ?: 0L
                }
            }
        }
        val type = runCatching { resolver.getType(uri) }.getOrNull()
            ?: mime?.takeIf { '*' !in it }
            ?: mimeOf(name ?: uri.lastPathSegment.orEmpty())
        var title = name?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment?.substringAfterLast('/') ?: "file"
        if ('.' !in title) MimeTypeMap.getSingleton().getExtensionFromMimeType(type)?.let { title += ".$it" }

        val length = runCatching { resolver.openFileDescriptor(uri, "r")?.use { it.statSize } }.getOrNull() ?: -1L
        // Not what the photo picker gave: photo access does not open that.
        val media = uri.authority == "media" && uri.path.orEmpty().startsWith("/external") &&
            (type.startsWith("image/") || type.startsWith("video/"))
        val persisted = length >= 0 && !(media && allPhotos) && mayPersist &&
            runCatching { resolver.takePersistableUriPermission(uri, READ) }.isSuccess
        if (length >= 0 && (persisted || media && allPhotos)) {
            return Pending(uri, title, type, modified, length, null, Taken(uri, title, type, length, modified, persisted = persisted))
        }
        return Pending(uri, title, type, modified, if (length >= 0) length else size, runCatching { resolver.openInputStream(uri) }.getOrNull(), null)
    }

    /** Copies what has to be copied and tells [read] before each block how much it has. Never throws. */
    fun take(id: String, held: Pending, read: (Long) -> Unit): Taken {
        held.direct?.let { return it }
        val stream = held.stream ?: return broken(held, "unreadable")
        val folder = File(root, id)
        val file = File(folder, fitName(held.name.replace('/', '_').replace('\u0000', '_').trimStart('.').ifEmpty { "file" }))
        return try {
            folder.mkdirs()
            stream.use { input ->
                file.outputStream().use { output ->
                    val buffer = ByteArray(1 shl 18)
                    var total = 0L
                    while (true) {
                        read(total)
                        val count = input.read(buffer)
                        if (count < 0) break
                        output.write(buffer, 0, count)
                        total += count
                    }
                }
            }
            Taken(uriOf(file), held.name, held.mime, file.length(), held.modified.takeIf { it > 0 } ?: file.lastModified(), copy = file)
        } catch (e: Exception) {
            folder.deleteRecursively()
            val full = (e as? IOException)?.cause.let { it is ErrnoException && it.errno == OsConstants.ENOSPC }
            broken(held, if (full) "full" else "unreadable")
        }
    }

    /** Moves a file Trey made itself into the outbox. */
    fun adopt(id: String, file: File, name: String, mime: String): Taken {
        val target = File(File(root, id), name)
        target.parentFile?.mkdirs()
        if (!file.renameTo(target)) return Taken(null, name, mime, 0, 0, why = "unreadable")
        return Taken(uriOf(target), name, mime, target.length(), target.lastModified(), copy = target)
    }

    private fun broken(held: Pending, why: String) = Taken(null, held.name, held.mime, 0, 0, why = why)

    fun uriOf(file: File): Uri = FileProvider.getUriForFile(context, "${context.packageName}.files", file)

    /** Lasts until [release], however soon the picker's screen closes. */
    fun holdTree(tree: Uri) {
        runCatching { resolver.takePersistableUriPermission(tree, READ) }
    }

    /** Folders are only read while they are packed. */
    fun releaseTrees() = resolver.persistedUriPermissions.map { it.uri }.filter(DocumentsContract::isTreeUri).forEach(::release)

    fun release(uri: Uri) {
        runCatching { resolver.releasePersistableUriPermission(uri, READ) }
    }

    fun delete(copy: File) {
        copy.parentFile?.takeIf { it.parentFile == root }?.deleteRecursively()
    }

    /** Folders of copies nobody remembers, left by a death in mid copy. */
    fun sweep(keep: Set<File>) {
        val folders = keep.mapNotNullTo(HashSet()) { it.parentFile }
        val old = System.currentTimeMillis() - 10 * 60_000
        root.listFiles()?.filter { it !in folders && it.lastModified() < old }?.forEach { it.deleteRecursively() }
    }

    fun thumb(taken: Uri?, copy: File?, mime: String): ByteArray? {
        val image = mime.startsWith("image/")
        if (!image && !mime.startsWith("video/")) return null
        if (copy == null) return taken?.let { thumbOf(context, it) }
        val size = Size(320, 320)
        return runCatching {
            jpeg(if (image) ThumbnailUtils.createImageThumbnail(copy, size, null) else ThumbnailUtils.createVideoThumbnail(copy, size, null))
        }.getOrElse {
            // ThumbnailUtils refuses names without a known extension.
            if (image) BitmapFactory.decodeFile(copy.path, BitmapFactory.Options().apply { inSampleSize = 8 })?.let(::jpeg) else null
        }
    }
}

/** SAF reports milliseconds while MediaStore reports seconds. Some providers expose neither. */
internal fun documentMtime(resolver: ContentResolver, uri: Uri): Long? {
    if (uri.scheme != ContentResolver.SCHEME_CONTENT) return null
    val column = if (uri.authority == MediaStore.AUTHORITY) "date_modified" else "last_modified"
    return runCatching {
        resolver.query(uri, arrayOf(column), null, null, null)?.use {
            if (it.moveToFirst()) modifiedTime(it) else null
        }
    }.getOrNull()
}

private fun modifiedTime(row: Cursor): Long? {
    val document = row.getColumnIndex("last_modified")
    if (document >= 0 && !row.isNull(document)) return row.getLong(document).takeIf { it > 0 }
    val media = row.getColumnIndex("date_modified")
    return if (media >= 0 && !row.isNull(media)) row.getLong(media).takeIf { it > 0 }?.times(1000) else null
}
