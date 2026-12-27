package app.trey

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.media.ThumbnailUtils
import android.net.Uri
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

    /** [open] was read from [uri] while the grant was alive. */
    class Pending(val uri: Uri, val name: String, val mime: String, val stream: InputStream?, val direct: Taken?)

    /** Cheap, and to be called for all uris first: holds on to each before copying starts. */
    fun hold(uri: Uri, mime: String?, allPhotos: Boolean): Pending {
        var name: String? = null
        var modified = 0L
        runCatching {
            resolver.query(uri, null, null, null, null)?.use {
                if (it.moveToFirst()) {
                    val n = it.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (n >= 0) name = it.getString(n)
                    val m = it.getColumnIndex("last_modified")
                    val d = it.getColumnIndex("date_modified")
                    if (m >= 0) modified = it.getLong(m) else if (d >= 0) modified = it.getLong(d) * 1000
                }
            }
        }
        val type = runCatching { resolver.getType(uri) }.getOrNull()
            ?: mime?.takeIf { '*' !in it }
            ?: mimeOf(name ?: uri.lastPathSegment.orEmpty())
        var title = name?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment?.substringAfterLast('/') ?: "file"
        if ('.' !in title) MimeTypeMap.getSingleton().getExtensionFromMimeType(type)?.let { title += ".$it" }

        val length = runCatching { resolver.openFileDescriptor(uri, "r")?.use { it.statSize } }.getOrNull() ?: -1L
        val media = uri.authority == "media" && (type.startsWith("image/") || type.startsWith("video/"))
        val persisted = length >= 0 && !(media && allPhotos) &&
            runCatching { resolver.takePersistableUriPermission(uri, READ) }.isSuccess
        if (length >= 0 && (persisted || media && allPhotos)) {
            return Pending(uri, title, type, null, Taken(uri, title, type, length, modified, persisted = persisted))
        }
        return Pending(uri, title, type, runCatching { resolver.openInputStream(uri) }.getOrNull(), null)
    }

    /** Copies what has to be copied. Never throws. */
    fun take(id: String, held: Pending): Taken {
        held.direct?.let { return it }
        val stream = held.stream ?: return broken(held, "unreadable")
        val folder = File(root, id)
        val file = File(folder, fitName(held.name.replace('/', '_').replace('\u0000', '_').trimStart('.').ifEmpty { "file" }))
        return try {
            folder.mkdirs()
            stream.use { input -> file.outputStream().use { input.copyTo(it, 1 shl 18) } }
            Taken(uriOf(file), held.name, held.mime, file.length(), file.lastModified(), copy = file)
        } catch (e: Exception) {
            folder.deleteRecursively()
            val full = (e as? IOException)?.cause.let { it is ErrnoException && it.errno == OsConstants.ENOSPC }
            broken(held, if (full) "full" else "unreadable")
        }
    }

    private fun broken(held: Pending, why: String) = Taken(null, held.name, held.mime, 0, 0, why = why)

    fun uriOf(file: File): Uri = FileProvider.getUriForFile(context, "${context.packageName}.files", file)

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
