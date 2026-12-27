package app.trey.core.fake

import java.awt.Color
import java.awt.image.BufferedImage
import java.io.ByteArrayOutputStream
import java.io.File
import javax.imageio.ImageIO

private val MIME = mapOf(
    "jpg" to "image/jpeg", "jpeg" to "image/jpeg", "png" to "image/png", "gif" to "image/gif", "bmp" to "image/bmp",
    "webp" to "image/webp", "heic" to "image/heic", "mp4" to "video/mp4", "mov" to "video/quicktime",
    "mkv" to "video/x-matroska", "3gp" to "video/3gpp", "webm" to "video/webm", "pdf" to "application/pdf",
    "txt" to "text/plain", "zip" to "application/zip",
)

fun mimeOf(file: File): String = MIME[file.extension.lowercase()] ?: "application/octet-stream"

fun isMedia(file: File): Boolean = mimeOf(file).let { it.startsWith("image/") || it.startsWith("video/") }

class Thumb(val jpeg: ByteArray, val w: Int, val h: Int)

/** Longest side 320; a plain dark picture for videos and anything Java cannot decode. */
fun thumbOf(file: File): Thumb {
    val image = if (mimeOf(file).startsWith("image/")) runCatching { ImageIO.read(file) }.getOrNull() else null
    val scale = image?.let { minOf(1.0, 320.0 / maxOf(it.width, it.height)) } ?: 1.0
    val width = image?.let { maxOf(1, (it.width * scale).toInt()) } ?: 320
    val height = image?.let { maxOf(1, (it.height * scale).toInt()) } ?: 180
    val small = BufferedImage(width, height, BufferedImage.TYPE_INT_RGB)
    val graphics = small.createGraphics()
    if (image == null) {
        graphics.color = Color(32, 32, 36)
        graphics.fillRect(0, 0, width, height)
    } else {
        graphics.drawImage(image.getScaledInstance(width, height, java.awt.Image.SCALE_SMOOTH), 0, 0, null)
    }
    graphics.dispose()
    val out = ByteArrayOutputStream()
    ImageIO.write(small, "jpg", out)
    return Thumb(out.toByteArray(), image?.width ?: 0, image?.height ?: 0)
}
