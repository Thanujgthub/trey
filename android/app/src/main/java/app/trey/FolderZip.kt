package app.trey

import android.content.ContentResolver
import android.net.Uri
import android.provider.DocumentsContract as Docs
import android.provider.DocumentsContract.Document as Doc
import java.io.File
import java.io.IOException
import java.text.Normalizer
import java.util.Locale
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

private const val MAX_BYTES = 2L shl 30
private const val ZIP_SPARE = 50L shl 20
private const val MAX_ENTRIES = 10_000
private const val MAX_DEPTH = 40
private const val MAX_PATH_BYTES = 1024
private const val ZIP_MIME = "application/zip"

internal class FolderZipFailure(val why: String) : IOException(why)

/** A bounded, streamed archive of one SAF tree. The caller owns the temporary archive. */
internal class FolderZip(
    private val resolver: ContentResolver,
    private val tree: Uri,
    private val file: File,
    private val checkActive: () -> Unit,
) {
    private val root = Docs.getTreeDocumentId(tree)
    private val buffer = ByteArray(256 * 1024)
    private val visited = HashSet<String>()
    private var entries = 0
    private var bytes = 0L

    fun write(): String {
        val rootUri = Docs.buildDocumentUriUsingTree(tree, root)
        val name = resolver.query(rootUri, arrayOf(Doc.COLUMN_DISPLAY_NAME), null, null, null)?.use {
            if (it.moveToFirst()) it.getString(0) else null
        } ?: "Folder"
        val zipName = runCatching { component(name) }.getOrDefault("Folder").let { fitName("$it.zip") }
        checkSpace()
        ZipOutputStream(file.outputStream().buffered()).use { zip ->
            children(zip, root, "", 0)
        }
        checkActive()
        return zipName
    }

    private fun children(zip: ZipOutputStream, id: String, parent: String, depth: Int) {
        if (depth >= MAX_DEPTH || !visited.add(id)) throw FolderZipFailure("folder-large")
        val names = HashSet<String>()
        val uri = Docs.buildChildDocumentsUriUsingTree(tree, id)
        val columns = arrayOf(Doc.COLUMN_DOCUMENT_ID, Doc.COLUMN_DISPLAY_NAME, Doc.COLUMN_MIME_TYPE, Doc.COLUMN_SIZE)
        val cursor = resolver.query(uri, columns, null, null, null) ?: throw IOException("No folder listing")
        cursor.use {
            while (it.moveToNext()) {
                checkActive()
                if (++entries > MAX_ENTRIES) throw FolderZipFailure("folder-large")
                val child = it.getString(0)
                val base = component(it.getString(1) ?: throw FolderZipFailure("folder-name"))
                val name = unique(base, names)
                val path = parent + name
                if (path.toByteArray(Charsets.UTF_8).size > MAX_PATH_BYTES) throw FolderZipFailure("folder-large")
                val directory = it.getString(2) == Doc.MIME_TYPE_DIR
                zip.putNextEntry(ZipEntry(if (directory) "$path/" else path))
                if (!directory) {
                    val size = if (it.isNull(3)) -1L else it.getLong(3)
                    if (size > MAX_BYTES - bytes) throw FolderZipFailure("folder-large")
                    copy(zip, Docs.buildDocumentUriUsingTree(tree, child))
                }
                zip.closeEntry()
                if (directory) children(zip, child, "$path/", depth + 1)
            }
        }
    }

    private fun copy(zip: ZipOutputStream, uri: Uri) {
        val stream = resolver.openInputStream(uri) ?: throw IOException("No document stream")
        stream.use {
            checkSpace()
            var nextSpaceCheck = bytes + (4L shl 20)
            while (true) {
                checkActive()
                val count = it.read(buffer)
                if (count < 0) break
                bytes += count
                if (bytes > MAX_BYTES) throw FolderZipFailure("folder-large")
                if (bytes >= nextSpaceCheck) {
                    checkSpace()
                    nextSpaceCheck = bytes + (4L shl 20)
                }
                zip.write(buffer, 0, count)
            }
        }
    }

    private fun checkSpace() {
        if (file.parentFile!!.usableSpace < ZIP_SPARE) throw FolderZipFailure("full")
    }

    private fun component(name: String): String {
        if (name.isBlank() || name == "." || name == ".." || name.endsWith('.') || name.endsWith(' ') ||
            name.any { it.isISOControl() || it in "/\\:<>|\"?*" } ||
            name.substringBefore('.').trimEnd().uppercase(Locale.ROOT) in windowsDevices
        ) throw FolderZipFailure("folder-name")
        return fitName(name)
    }

    private fun unique(base: String, names: MutableSet<String>): String {
        var name = base
        var index = 1
        while (!names.add(Normalizer.normalize(name, Normalizer.Form.NFC).uppercase(Locale.ROOT))) {
            val dot = base.lastIndexOf('.')
            val suffix = " (${++index})"
            val ext = if (dot > 0 && base.length - dot <= 20) base.substring(dot) else ""
            val room = (220 - suffix.length - ext.toByteArray(Charsets.UTF_8).size).coerceAtLeast(1)
            name = if (ext.isNotEmpty()) fitName(base.substring(0, dot), room) + suffix + ext
            else fitName(base, room) + suffix
        }
        return name
    }

    companion object {
        const val MIME = ZIP_MIME
        private val windowsDevices = setOf("CON", "PRN", "AUX", "NUL") +
            (0..9).flatMap { listOf("COM$it", "LPT$it") }
    }
}
