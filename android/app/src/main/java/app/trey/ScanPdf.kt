package app.trey

import android.graphics.Bitmap
import java.io.BufferedOutputStream
import java.io.File
import java.io.IOException
import java.util.Locale

private const val A4_WIDTH = 595

/** Writes JPEG pages as PDF image streams, keeping only one decoded bitmap in memory. */
internal fun writeScanPdf(to: File, count: Int, pageOf: (Int) -> Bitmap) {
    to.outputStream().use { file ->
        BufferedOutputStream(file).use { out ->
            val offsets = LongArray(3 + count * 4)
            fun ascii(text: String) = out.write(text.toByteArray(Charsets.US_ASCII))
            fun position(): Long {
                out.flush()
                return file.channel.position()
            }
            fun start(id: Int) {
                offsets[id] = position()
                ascii("$id 0 obj\n")
            }
            fun obj(id: Int, value: String) {
                start(id)
                ascii("$value\nendobj\n")
            }
            ascii("%PDF-1.4\n")
            obj(1, "<< /Type /Catalog /Pages 2 0 R >>")
            val kids = (0 until count).joinToString(" ") { "${it * 4 + 3} 0 R" }
            obj(2, "<< /Type /Pages /Kids [$kids] /Count $count >>")
            for (index in 0 until count) {
                val pageId = index * 4 + 3
                val imageId = pageId + 1
                val lengthId = pageId + 2
                val contentId = pageId + 3
                val page = pageOf(index)
                try {
                    val height = (A4_WIDTH * page.height / page.width).coerceIn(1, 14_400)
                    obj(pageId, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 $A4_WIDTH $height] " +
                        "/Resources << /XObject << /Im $imageId 0 R >> >> /Contents $contentId 0 R >>")
                    start(imageId)
                    ascii("<< /Type /XObject /Subtype /Image /Width ${page.width} /Height ${page.height} " +
                        "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length $lengthId 0 R >>\nstream\n")
                    val imageStart = position()
                    if (!page.compress(Bitmap.CompressFormat.JPEG, 85, out)) throw IOException("Could not encode a page")
                    val length = position() - imageStart
                    ascii("\nendstream\nendobj\n")
                    obj(lengthId, length.toString())
                    val draw = "q\n$A4_WIDTH 0 0 $height 0 0 cm\n/Im Do\nQ\n"
                    obj(contentId, "<< /Length ${draw.length} >>\nstream\n${draw}endstream")
                } finally {
                    page.recycle()
                }
            }
            val index = position()
            ascii("xref\n0 ${offsets.size}\n0000000000 65535 f \n")
            for (offset in offsets.drop(1)) ascii(String.format(Locale.ROOT, "%010d 00000 n \n", offset))
            ascii("trailer\n<< /Size ${offsets.size} /Root 1 0 R >>\nstartxref\n$index\n%%EOF\n")
        }
    }
}
