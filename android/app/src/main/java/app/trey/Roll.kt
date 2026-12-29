package app.trey

import android.Manifest
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.StructStat
import android.provider.MediaStore
import android.util.Size
import app.trey.core.FinalFailure
import app.trey.core.Opened
import app.trey.core.ShotInfo
import app.trey.core.Source
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.util.concurrent.Callable
import java.util.concurrent.Executors

private const val PAGE = 200
private const val THUMB = 320

/** Longest side at most 320, JPEG 80. Null when the picture cannot be read. */
fun jpeg(bitmap: Bitmap): ByteArray {
    val side = maxOf(bitmap.width, bitmap.height)
    val small = if (side <= THUMB) bitmap else Bitmap.createScaledBitmap(
        bitmap, maxOf(1, bitmap.width * THUMB / side), maxOf(1, bitmap.height * THUMB / side), true,
    )
    return ByteArrayOutputStream().also { small.compress(Bitmap.CompressFormat.JPEG, 80, it) }.toByteArray()
}

fun thumbOf(context: Context, uri: Uri): ByteArray? =
    runCatching { jpeg(context.contentResolver.loadThumbnail(uri, Size(THUMB, THUMB), null)) }.getOrNull()

/**
 * The camera roll: every photo and video Trey did not save itself.
 * [changed] runs on the roll's own thread with the screen list and what appeared or vanished.
 */
class Roll(
    private val context: Context,
    private val changed: (all: List<Shot>, added: List<Shot>, gone: List<String>) -> Unit,
) {
    private class Row(val shot: Shot, val added: Long, val modified: Long, val w: Int, val h: Int, val screen: Boolean)

    private val thread = HandlerThread("trey-roll").apply { start() }
    private val handler = Handler(thread.looper)
    private val thumbs = Executors.newFixedThreadPool(4)
    private val files = MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL)

    // Only touched on the roll thread.
    private var known = emptyList<Row>()
    private var depth = PAGE
    private var ended = false
    private var loaded = false

    private val update = Runnable { load() }

    init {
        val observer = object : ContentObserver(handler) {
            override fun onChange(selfChange: Boolean) {
                // Not put off again: a large file being written tells of itself all the time.
                if (!handler.hasCallbacks(update)) handler.postDelayed(update, 400)
            }
        }
        for (uri in listOf(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, MediaStore.Video.Media.EXTERNAL_CONTENT_URI)) {
            context.contentResolver.registerContentObserver(uri, true, observer)
        }
    }

    private fun granted(permission: String) = context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    fun access(): PhotoAccess = when {
        Build.VERSION.SDK_INT >= 33 && (granted(Manifest.permission.READ_MEDIA_IMAGES) || granted(Manifest.permission.READ_MEDIA_VIDEO)) -> PhotoAccess.All
        Build.VERSION.SDK_INT >= 34 && granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) -> PhotoAccess.Some
        Build.VERSION.SDK_INT < 33 && granted(Manifest.permission.READ_EXTERNAL_STORAGE) -> PhotoAccess.All
        else -> PhotoAccess.None
    }

    fun reload() {
        handler.post(update)
    }

    fun more() {
        handler.post {
            if (!ended) {
                depth = known.size + PAGE
                load()
            }
        }
    }

    private fun load() {
        val now = if (access() == PhotoAccess.None) emptyList() else runCatching { rows(limit = depth) }.getOrNull() ?: return
        val old = known
        val oldEnded = ended
        known = now
        ended = now.size < depth
        val oldIds = old.mapTo(HashSet()) { it.shot.id }
        val newIds = now.mapTo(HashSet()) { it.shot.id }
        // Entries that only slid into or out of the window are neither new nor gone.
        // The first look is not news.
        val added = if (!loaded) emptyList() else now.filter { it.shot.id !in oldIds && (oldEnded || old.isEmpty() || it.added >= old.last().added) }
        loaded = true
        val gone = old.filter { it.shot.id !in newIds && (ended || now.isEmpty() || it.added >= now.last().added) }
        changed(now.map { it.shot }, added.map { it.shot }, gone.map { "m-${it.shot.id}" })
    }

    private fun rows(where: String? = null, args: Array<String>? = null, limit: Int? = null): List<Row> {
        var selection = "media_type IN (1, 3) AND is_pending = 0 AND (relative_path IS NULL OR relative_path NOT LIKE '%/Trey/%')"
        if (Build.VERSION.SDK_INT >= 30) selection += " AND is_trashed = 0"
        if (where != null) selection += " AND $where"
        val query = Bundle().apply {
            putString(ContentResolver.QUERY_ARG_SQL_SELECTION, selection)
            putStringArray(ContentResolver.QUERY_ARG_SQL_SELECTION_ARGS, args)
            putString(ContentResolver.QUERY_ARG_SQL_SORT_ORDER, "date_added DESC, _id DESC")
            if (limit != null) putInt(ContentResolver.QUERY_ARG_LIMIT, limit)
        }
        val columns = arrayOf("_id", "_display_name", "mime_type", "_size", "date_added", "date_modified", "duration", "width", "height", "relative_path")
        return context.contentResolver.query(files, columns, query, null)?.use { row ->
            buildList {
                // Android 10 ignores the limit in the query.
                while ((limit == null || size < limit) && row.moveToNext()) {
                    val id = row.getLong(0)
                    val mime = row.getString(2) ?: "image/jpeg"
                    val base = if (mime.startsWith("video/")) MediaStore.Video.Media.EXTERNAL_CONTENT_URI
                    else MediaStore.Images.Media.EXTERNAL_CONTENT_URI
                    val added = row.getLong(4)
                    val shot = Shot(
                        id, ContentUris.withAppendedId(base, id), row.getString(1) ?: "", mime,
                        row.getLong(3), added * 1000, row.getLong(6),
                    )
                    val screen = row.getString(9).orEmpty().split('/').any { it.equals("Screenshots", true) }
                    add(Row(shot, added, row.getLong(5) * 1000, row.getInt(7), row.getInt(8), screen))
                }
            }
        }.orEmpty()
    }

    /** For the laptop, on core's thread. */
    fun shots(before: Long?, limit: Int): List<ShotInfo> {
        if (access() == PhotoAccess.None) return emptyList()
        // taken is date_added * 1000; round up so "taken < before" holds.
        val where = before?.let { "date_added < ?" }
        val args = before?.let { arrayOf(((it + 999) / 1000).toString()) }
        var page = rows(where, args, limit)
        if (page.size == limit) {
            val last = page.last()
            page = page + rows("date_added = ? AND _id < ?", arrayOf(last.added.toString(), last.shot.id.toString()))
        }
        return info(page)
    }

    /** What the laptop is told about shots that just appeared. */
    fun info(ids: List<Shot>, limit: Int): List<ShotInfo> {
        val wanted = ids.take(limit).mapTo(HashSet()) { it.id }
        return info(known.filter { it.shot.id in wanted })
    }

    private fun info(rows: List<Row>): List<ShotInfo> = thumbs.invokeAll(
        rows.map { row ->
            Callable {
                val s = row.shot
                ShotInfo(
                    "m-${s.id}", s.name, s.mime, s.size, s.taken, row.w, row.h, s.lengthMs,
                    thumbOf(context, s.uri) ?: ByteArray(0),
                    // Only one just made goes on the laptop's clipboard, not an old one that only now came into sight.
                    row.screen && System.currentTimeMillis() / 1000 - row.added < 120,
                )
            }
        },
    ).map { it.get() }

    /** The newest photo, for the notification's button. */
    fun lastPhoto(): Shot? =
        if (access() == PhotoAccess.None) null else runCatching { rows("media_type = 1", limit = 1).firstOrNull()?.shot }.getOrNull()

    /** The original file of shot `m-<id>`, from [offset]. */
    fun open(id: String, offset: Long): Opened {
        val number = id.removePrefix("m-").toLongOrNull() ?: return Opened.No("gone")
        if (access() == PhotoAccess.None) return Opened.No("denied")
        val row = runCatching { rows("_id = ?", arrayOf(number.toString())).firstOrNull() }.getOrNull() ?: return Opened.No("gone")
        return try {
            val uri = if (granted(Manifest.permission.ACCESS_MEDIA_LOCATION)) MediaStore.setRequireOriginal(row.shot.uri)
            else row.shot.uri
            Opened.Ready(fileSource(context, uri, offset, row.shot.name, row.shot.mime, row.modified) {})
        } catch (e: Exception) {
            Opened.No("unreadable")
        }
    }
}

/** A file behind a uri, positioned at [offset]. */
fun fileSource(context: Context, uri: Uri, offset: Long, name: String, mime: String, mtime: Long, closed: () -> Unit): Source {
    val descriptor = context.contentResolver.openFileDescriptor(uri, "r") ?: throw IOException("no descriptor")
    val input = ParcelFileDescriptor.AutoCloseInputStream(descriptor)
    val original = try {
        if (descriptor.statSize < 0) throw IOException("not a file")
        input.channel.position(offset)
        Os.fstat(descriptor.fileDescriptor)
    } catch (e: Exception) {
        runCatching { input.close() }
        throw e
    }
    val told = documentMtime(context.contentResolver, uri)
    return object : Source {
        override val name = name
        override val mime = mime
        override val size = original.st_size
        override val mtime = mtime
        override fun read(buffer: ByteArray): Int = try {
            input.read(buffer)
        } catch (e: IOException) {
            throw FinalFailure("unreadable", e)
        }

        override fun unchanged(): Boolean = runCatching {
            if (!original.same(Os.fstat(descriptor.fileDescriptor))) return false
            val now = documentMtime(context.contentResolver, uri)
            if (told != null && now != null) {
                if (told != now) return false
                // Opening a document once more may fetch it from the internet again. MediaStore hears late of a change.
                if (uri.authority != MediaStore.AUTHORITY) return true
            }
            // Another file may lie there by now.
            context.contentResolver.openFileDescriptor(uri, "r")?.use { original.same(Os.fstat(it.fileDescriptor)) } ?: false
        }.getOrDefault(false)

        override fun close() {
            try {
                input.close()
            } finally {
                closed()
            }
        }
    }
}

/** Not by inode: Android opens the same untouched file by different ways, each with its own. */
private fun StructStat.same(now: StructStat) = st_size == now.st_size && st_mtim == now.st_mtim
