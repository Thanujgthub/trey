package app.trey.core

import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.Base64

class ProtocolTest {
    @Test
    fun pairingVector() {
        val nonceL = ByteArray(32) { it.toByte() }
        val nonceP = ByteArray(32) { (it + 32).toByte() }
        assertEquals("Yw3NKWbEM2aRElRIu7JbT/QSpJxzLbLIq8G4WBvXEN0=", Base64.getEncoder().encodeToString(sha256(nonceL)))
        assertEquals("814171", pairCode(sha256("laptop".toByteArray()), sha256("phone".toByteArray()), nonceL, nonceP))
    }

    @Test
    fun names() {
        assertEquals("passwd", safeName("../../etc/passwd"))
        assertEquals("evil.exe", safeName("C:\\Windows\\evil.exe"))
        assertEquals("b", safeName("a/b/"))
        assertEquals("ab.txt", safeName("a<>:\"|?*b.txt"))
        assertEquals("ab", safeName("a\u0000\u0007\u001f\u007f\u009fb"))
        assertEquals("holidaygpj.exe", safeName("holiday\u202Egpj.exe"))
        assertEquals("👨\u200D👩\u200D👧.jpg", safeName("👨\u200D👩\u200D👧.jpg"))
        assertEquals("file", safeName(""))
        assertEquals("file", safeName(".."))
        assertEquals("file", safeName("."))
        assertEquals("file", safeName("///"))
        assertEquals("name", safeName("name. . ."))
        assertEquals("_CON", safeName("CON"))
        assertEquals("_com1.txt", safeName("com1.txt"))
        assertEquals("console.txt", safeName("console.txt"))
        assertEquals(".hidden", safeName(".hidden"))
        assertEquals("party 🎉.jpg", safeName("party 🎉.jpg"))
        assertEquals("ab", safeName("a\uD800b"))
        val long = safeName("x".repeat(300) + ".jpeg")
        assertEquals("x".repeat(175) + ".jpeg", long)
        val emoji = safeName("🎉".repeat(200) + ".png")
        assertEquals("🎉".repeat(59) + ".png", emoji) // 240 bytes, no half emoji
    }

    @Test
    fun folders() {
        assertEquals("", safeDir(""))
        assertEquals("a/b", safeDir("/a//./../b/"))
        assertEquals("_NUL/c", safeDir("NUL\\...\\c. "))
    }
}
