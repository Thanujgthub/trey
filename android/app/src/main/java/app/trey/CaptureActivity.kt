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
import android.graphics.pdf.PdfDocument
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
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import androidx.lifecycle.lifecycleScope
import app.trey.ui.Page
import app.trey.ui.TreyTheme
import app.trey.ui.day
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID

private const val TAKING = "taking"
private const val TAKEN = "taken"

/** Pixels on the long side of a scanned page: sharp enough to read, small enough to send. */
private const val PAGE_PIXELS = 2000

/** A4 is this wide in points. */
private const val PAGE_WIDTH = 595

/**
 * The phone's own camera, for the laptop: a photo goes over as it is, a scan as a one-page PDF.
 * Through the camera app, so Trey needs no camera permission.
 */
class CaptureActivity : ComponentActivity() {
    private val live get() = (application as TreyApp).live
    private val scan get() = intent.getBooleanExtra(SCAN, false)
    private var file: File? = null

    private val camera = registerForActivityResult(ActivityResultContracts.TakePicture()) { taken ->
        val shot = file
        if (!taken || shot == null || shot.length() == 0L) {
            shot?.delete()
            finish()
        } else if (scan) {
            preview(shot)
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
        val before = savedInstanceState?.getString(TAKING)
        if (before == null) {
            // What an earlier go left behind, when the system ended it halfway.
            val now = System.currentTimeMillis()
            folder().listFiles()?.filter { now - it.lastModified() > 10 * 60_000L }?.forEach { it.delete() }
            take()
        } else {
            // The camera is still open, or has just answered: the result comes to this screen.
            file = File(before)
            // The page was already on the screen: it has to be there again.
            if (savedInstanceState.getBoolean(TAKEN)) preview(File(before))
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString(TAKING, file?.path)
        outState.putBoolean(TAKEN, previewing)
    }

    private fun folder() = File(cacheDir, "captures").apply { mkdirs() }

    private var previewing = false

    private fun take() {
        previewing = false
        file?.delete()
        val shot = File(folder(), "${UUID.randomUUID()}.jpg").also { file = it }
        val uri = FileProvider.getUriForFile(this, "$packageName.files", shot)
        if (runCatching { camera.launch(uri) }.isFailure) {
            tell("No camera app found")
            finish()
        }
    }

    private fun send(what: File, name: String, mime: String) {
        live.sendCapture(what, name, mime)
        tell(if (live.link.value == LinkState.Connected) "On your laptop" else "Goes when the laptop is back")
        finish()
    }

    private fun tell(line: String) = Toast.makeText(applicationContext, line, Toast.LENGTH_SHORT).show()

    private fun preview(shot: File) {
        previewing = true
        lifecycleScope.launch {
            val page = withContext(Dispatchers.Default) { runCatching { pageOf(shot) }.getOrNull() }
            if (page == null) {
                tell("Could not read the picture")
                finish()
                return@launch
            }
            val image = page.asImageBitmap()
            setContent {
                TreyTheme {
                    Column(Modifier.fillMaxSize().background(Page).safeDrawingPadding().padding(16.dp)) {
                        Image(image, "Scanned page", Modifier.weight(1f).fillMaxWidth(), contentScale = ContentScale.Fit)
                        Row(Modifier.fillMaxWidth().padding(top = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            TextButton(::take, Modifier.heightIn(min = 48.dp)) { Text("Retake") }
                            Button({ sendPage(page, shot) }, Modifier.weight(1f).heightIn(min = 48.dp)) { Text("Send to laptop") }
                        }
                    }
                }
            }
        }
    }

    private var sending = false

    private fun sendPage(page: Bitmap, shot: File) {
        if (sending) return
        sending = true
        lifecycleScope.launch {
            val pdf = File(folder(), "${UUID.randomUUID()}.pdf")
            val written = withContext(Dispatchers.IO) { runCatching { write(page, pdf) }.isSuccess }
            if (written) {
                shot.delete()
                send(pdf, "Scan.pdf", "application/pdf")
            } else {
                sending = false
                tell("Could not make the PDF")
            }
        }
    }

    private fun write(page: Bitmap, to: File) {
        val document = PdfDocument()
        try {
            val height = PAGE_WIDTH * page.height / page.width
            val sheet = document.startPage(PdfDocument.PageInfo.Builder(PAGE_WIDTH, height, 1).create())
            sheet.canvas.drawBitmap(page, null, Rect(0, 0, PAGE_WIDTH, height), Paint(Paint.FILTER_BITMAP_FLAG))
            document.finishPage(sheet)
            to.outputStream().use(document::writeTo)
        } finally {
            document.close()
        }
    }

    /** The picture the right way up, cut to the paper where it stands out, in clear grey. */
    private fun pageOf(shot: File): Bitmap {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(shot.path, bounds)
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= PAGE_PIXELS) sample *= 2
        val raw = BitmapFactory.decodeFile(shot.path, BitmapFactory.Options().apply { inSampleSize = sample })!!

        val turn = Matrix()
        when (ExifInterface(shot.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)) {
            ExifInterface.ORIENTATION_ROTATE_90 -> turn.postRotate(90f)
            ExifInterface.ORIENTATION_ROTATE_180 -> turn.postRotate(180f)
            ExifInterface.ORIENTATION_ROTATE_270 -> turn.postRotate(270f)
        }
        val upright = Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, turn, true)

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
        return page
    }

    /**
     * The box around the rows and columns that are mostly bright: a sheet on a darker table.
     * shortcut: straight cut only, no straightening of a sheet seen at an angle; use a document scanner library if that is wanted.
     */
    private fun paper(picture: Bitmap): Rect {
        val whole = Rect(0, 0, picture.width, picture.height)
        val width = 200
        val height = maxOf(1, width * picture.height / picture.width)
        val small = Bitmap.createScaledBitmap(picture, width, height, true)
        val pixels = IntArray(width * height).also { small.getPixels(it, 0, width, 0, 0, width, height) }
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
