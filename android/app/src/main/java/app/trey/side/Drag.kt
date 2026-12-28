package app.trey.side

import android.content.ClipData
import android.content.ClipDescription
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Point
import android.graphics.RectF
import android.graphics.Typeface
import android.text.TextPaint
import android.text.TextUtils
import android.view.View
import app.trey.BarItem

/** What goes into another app: a text as it is, files by their uri and real type. */
fun clipOf(set: List<BarItem>): ClipData? {
    set.first().text?.let { return ClipData.newPlainText("Trey", it) }
    val whole = set.filter { it.uri != null }
    if (whole.isEmpty()) return null
    val types = whole.map { it.mime ?: "application/octet-stream" }.distinct()
    return clipOf(whole.first().name, types, whole.map { it.uri!! })
}

fun clipOf(name: String, types: List<String>, uris: List<android.net.Uri>) =
    ClipData(ClipDescription(name, types.toTypedArray()), ClipData.Item(uris.first())).also { clip ->
        uris.drop(1).forEach { clip.addItem(ClipData.Item(it)) }
    }

/** The thumbnail with round corners under the finger, or the name on black. */
private class Shadow(view: View, private val picture: Bitmap?, private val name: String) : View.DragShadowBuilder(view) {
    private val density = view.resources.displayMetrics.density
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val text = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
        color = -1
        textSize = 14 * view.resources.displayMetrics.scaledDensity
        typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
    }
    private val label = TextUtils.ellipsize(name, text, 180 * density, TextUtils.TruncateAt.MIDDLE).toString()

    private val width = if (picture != null) 88 * density else text.measureText(label) + 28 * density
    private val height = if (picture != null) 88 * density else text.textSize + 24 * density

    override fun onProvideShadowMetrics(size: Point, touch: Point) {
        size.set(width.toInt(), height.toInt())
        touch.set(size.x / 2, size.y / 2)
    }

    override fun onDrawShadow(canvas: Canvas) {
        val box = RectF(0f, 0f, width, height)
        val round = 12 * density
        if (picture == null) {
            paint.color = -0x1000000
            canvas.drawRoundRect(box, round, round, paint)
            canvas.drawText(label, 14 * density, height / 2 - (text.ascent() + text.descent()) / 2, text)
            return
        }
        canvas.clipPath(Path().apply { addRoundRect(box, round, round, Path.Direction.CW) })
        val scale = maxOf(width / picture.width, height / picture.height)
        canvas.translate((width - picture.width * scale) / 2, (height - picture.height * scale) / 2)
        canvas.scale(scale, scale)
        canvas.drawBitmap(picture, 0f, 0f, paint)
    }
}

fun drag(view: View, clip: ClipData, picture: Bitmap?, name: String): Boolean = runCatching {
    view.startDragAndDrop(clip, Shadow(view, picture, name), "trey", View.DRAG_FLAG_GLOBAL or View.DRAG_FLAG_GLOBAL_URI_READ)
}.getOrDefault(false)
