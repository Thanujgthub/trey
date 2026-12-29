package app.trey

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.ColorMatrix
import android.graphics.ColorMatrixColorFilter
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Rect
import android.media.ExifInterface
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Button
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import androidx.lifecycle.lifecycleScope
import app.trey.ui.Page
import app.trey.ui.TreyTheme
import app.trey.ui.day
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.util.UUID

private const val PAGE_PIXELS = 2200
private const val PREVIEW_PIXELS = 1100
private const val MAX_PAGES = 30

/** The phone's camera supplies photos and pages without a camera permission for Trey. */
class CaptureActivity : ComponentActivity() {
    private val live get() = (application as TreyApp).live
    private val scan get() = intent.getBooleanExtra(SCAN, false)
    private var session = UUID.randomUUID().toString()
    private val roots get() = File(cacheDir, "captures")
    private val directory get() = File(roots, session)
    private var pending: File? = null
    private var replace = false
    private val pages = mutableStateListOf<File>()
    private var image by mutableStateOf<Bitmap?>(null)
    private var taking by mutableStateOf(false)
    private var sending by mutableStateOf(false)

    private val camera = registerForActivityResult(ActivityResultContracts.TakePicture()) { captured ->
        val shot = pending
        pending = null
        taking = false
        if (!captured || shot == null || shot.length() == 0L) {
            shot?.delete()
            // Back in a new process, the page before is not on the screen yet.
            if (pages.isEmpty()) finish() else if (image == null) showPage(pages.last(), true)
        } else if (scan) {
            showPage(shot, replace)
        } else {
            send(shot, "Photo ${day(System.currentTimeMillis(), "yyyy-MM-dd HH.mm.ss")}.jpg", "image/jpeg")
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (live.peer() == null) {
            tell("Open Trey to connect your laptop first")
            finish()
            return
        }
        if (savedInstanceState == null) {
            val cutoff = System.currentTimeMillis() - 24 * 3_600_000L
            roots.listFiles()?.filter { it.lastModified() < cutoff }?.forEach { it.deleteRecursively() }
        } else {
            session = savedInstanceState.getString("session") ?: session
            replace = savedInstanceState.getBoolean("replace")
            pending = savedInstanceState.getString("pending")?.let { File(if (scan) directory else roots, it) }
            taking = pending != null
            pages.addAll(savedInstanceState.getStringArrayList("pages").orEmpty().map { File(directory, it) })
        }
        if (scan) setContent { TreyTheme { Scan() } }
        when {
            savedInstanceState == null -> take(false)
            pending != null -> Unit
            pages.isNotEmpty() -> showPage(pages.last(), true)
            else -> finish()
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString("session", session)
        outState.putString("pending", pending?.name)
        outState.putBoolean("replace", replace)
        outState.putStringArrayList("pages", ArrayList(pages.map { it.name }))
    }

    override fun onDestroy() {
        if (isFinishing) {
            pending?.delete()
            if (scan) directory.deleteRecursively()
        }
        super.onDestroy()
    }

    private fun take(retake: Boolean) {
        if (taking || sending) return
        replace = retake
        val folder = if (scan) directory else roots
        folder.mkdirs()
        val shot = File(folder, "${UUID.randomUUID()}.jpg")
        pending = shot
        taking = true
        if (runCatching { camera.launch(FileProvider.getUriForFile(this, "$packageName.files", shot)) }.isFailure) {
            pending = null
            taking = false
            shot.delete()
            tell("No camera app found")
            if (pages.isEmpty()) finish()
        }
    }

    private fun send(what: File, name: String, mime: String) {
        live.sendCapture(what, name, mime)
        tell(if (live.link.value == LinkState.Connected) "Sending to your laptop" else "Goes when the laptop is back")
        finish()
    }

    private fun tell(line: String) = Toast.makeText(applicationContext, line, Toast.LENGTH_SHORT).show()

    private fun showPage(shot: File, retake: Boolean) {
        taking = true
        // On the list before it is read: only the list outlives a process that Android ends meanwhile.
        val old = when {
            shot in pages -> null
            retake && pages.isNotEmpty() -> pages.set(pages.lastIndex, shot)
            else -> null.also { pages.add(shot) }
        }
        lifecycleScope.launch {
            val page = withContext(Dispatchers.Default) { runCatching { pageOf(shot, PREVIEW_PIXELS) }.getOrNull() }
            taking = false
            if (page == null) {
                if (old != null) pages[pages.lastIndex] = old else pages.remove(shot)
                shot.delete()
                tell("Could not read the picture")
                if (image == null) if (pages.isEmpty()) finish() else showPage(pages.last(), true)
                return@launch
            }
            old?.delete()
            image = page
        }
    }

    @Composable
    private fun Scan() {
        Column(Modifier.fillMaxSize().background(Page).safeDrawingPadding().padding(16.dp)) {
            Text("Page ${pages.size.coerceAtLeast(1)}")
            val preview = image
            if (preview != null) {
                Image(preview.asImageBitmap(), "Scanned page", Modifier.weight(1f).fillMaxWidth(), contentScale = ContentScale.Fit)
                Row(Modifier.fillMaxWidth().padding(top = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton({ take(true) }, Modifier.weight(1f).heightIn(min = 48.dp), enabled = !taking && !sending) { Text("Retake") }
                    TextButton({ take(false) }, Modifier.weight(1f).heightIn(min = 48.dp), enabled = !taking && !sending && pages.size < MAX_PAGES) {
                        Text("Add page")
                    }
                }
                Button(::sendPdf, Modifier.fillMaxWidth().heightIn(min = 48.dp), enabled = !taking && !sending) {
                    Text(if (sending) "Making PDF" else "Send PDF")
                }
            }
        }
    }

    private fun sendPdf() {
        if (taking || sending || pages.isEmpty()) return
        sending = true
        val shots = pages.toList()
        val pdf = File(roots, "${UUID.randomUUID()}.pdf")
        lifecycleScope.launch {
            var sent = false
            try {
                withContext(Dispatchers.IO) {
                    writeScanPdf(pdf, shots.size) { index ->
                        ensureActive()
                        pageOf(shots[index], PAGE_PIXELS)
                    }
                }
                send(pdf, "Scan.pdf", "application/pdf")
                sent = true
            } catch (e: CancellationException) {
                throw e
            } catch (_: Throwable) {
                // Also when the memory is not enough for a page.
                tell("Could not make the PDF")
            } finally {
                if (!sent) pdf.delete()
                sending = false
            }
        }
    }

    /** The picture the right way up, cut to the paper where it stands out, in clear grey. */
    private fun pageOf(shot: File, maxPixels: Int): Bitmap {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(shot.path, bounds)
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / sample > maxPixels) sample *= 2
        val raw = BitmapFactory.decodeFile(shot.path, BitmapFactory.Options().apply { inSampleSize = sample })
            ?: throw IOException("No page image")

        val turn = Matrix()
        when (ExifInterface(shot.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)) {
            ExifInterface.ORIENTATION_ROTATE_90 -> turn.postRotate(90f)
            ExifInterface.ORIENTATION_ROTATE_180 -> turn.postRotate(180f)
            ExifInterface.ORIENTATION_ROTATE_270 -> turn.postRotate(270f)
        }
        val upright = Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, turn, true)
        if (raw !== upright) raw.recycle()

        val cut = paper(upright)
        val page = Bitmap.createBitmap(cut.width(), cut.height(), Bitmap.Config.ARGB_8888)
        // Grey, with the paper pushed to white and the ink to black.
        val clear = ColorMatrix().apply { setSaturation(0f) }
        val contrast = 1.4f
        val shift = (1 - contrast) * 128 + 16
        clear.postConcat(
            ColorMatrix(
                floatArrayOf(
                    contrast, 0f, 0f, 0f, shift,
                    0f, contrast, 0f, 0f, shift,
                    0f, 0f, contrast, 0f, shift,
                    0f, 0f, 0f, 1f, 0f,
                ),
            ),
        )
        Canvas(page).drawBitmap(upright, cut, Rect(0, 0, page.width, page.height), Paint().apply { colorFilter = ColorMatrixColorFilter(clear) })
        upright.recycle()
        return page
    }

    /**
     * The box around the rows and columns that are mostly bright: a sheet on a darker table.
     * shortcut: straight cut only, no straightening of a sheet seen at an angle; use a document scanner library if that is wanted.
     */
    private fun paper(picture: Bitmap): Rect {
        val whole = Rect(0, 0, picture.width, picture.height)
        val longest = maxOf(picture.width, picture.height)
        val width = maxOf(1, 200 * picture.width / longest)
        val height = maxOf(1, 200 * picture.height / longest)
        val small = Bitmap.createScaledBitmap(picture, width, height, true)
        val pixels = IntArray(width * height).also { small.getPixels(it, 0, width, 0, 0, width, height) }
        if (small !== picture) small.recycle()
        val light = IntArray(pixels.size) { pixels[it].let { p -> ((p shr 16 and 0xFF) * 3 + (p shr 8 and 0xFF) * 6 + (p and 0xFF)) / 10 } }
        // Halfway between the darkest and the brightest there is much of.
        val sorted = light.sortedArray()
        val dark = sorted[sorted.size / 20]
        val bright = sorted[sorted.size * 19 / 20]
        if (bright - dark < 40) return whole
        val edge = (dark + bright) / 2
        val rows = (0 until height).filter { y -> (0 until width).count { light[y * width + it] > edge } > width * 0.4f }
        val columns = (0 until width).filter { x -> (0 until height).count { light[it * width + x] > edge } > height * 0.4f }
        if (rows.isEmpty() || columns.isEmpty()) return whole
        val cut = Rect(
            columns.first() * picture.width / width,
            rows.first() * picture.height / height,
            (columns.last() + 1) * picture.width / width,
            (rows.last() + 1) * picture.height / height,
        )
        // In doubt, everything: a bit of table is better than a cut-off line.
        val enough = cut.width() >= picture.width * 0.5f && cut.height() >= picture.height * 0.4f
        return if (enough && cut.intersect(whole)) cut else whole
    }

    companion object {
        /** Intent extra: a page to scan, not a photo. */
        const val SCAN = "scan"
    }
}
