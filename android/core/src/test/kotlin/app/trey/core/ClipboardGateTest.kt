package app.trey.core

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardGateTest {
    @Test
    fun suppressDuplicateAToAWhenEarHears() {
        // First arrival of "A" writes to clipboard.
        assertTrue(
            ClipboardGate.shouldWriteFromLaptop(
                text = "alpha",
                secret = false,
                old = false,
                how = "copy",
                held = null,
                earHears = true,
            ),
        )
        // Duplicate "A -> A" while held == "alpha" and earHears == true is suppressed (no keyboard timestamp bump).
        assertFalse(
            ClipboardGate.shouldWriteFromLaptop(
                text = "alpha",
                secret = false,
                old = false,
                how = "copy",
                held = "alpha",
                earHears = true,
            ),
        )
        assertFalse(
            shouldWriteFromLaptop(
                text = "alpha",
                secret = false,
                old = false,
                how = "share",
                held = "alpha",
                earHears = true,
            ),
        )
    }

    @Test
    fun allowsAToBToAProgression() {
        var held: String? = null

        // Laptop sends A -> written, held = A.
        assertTrue(shouldWriteFromLaptop("A", secret = false, old = false, how = "copy", held = held, earHears = true))
        held = "A"

        // User copies B on phone (Ear hears B, so held becomes "B" or null) or laptop sends B.
        assertTrue(shouldWriteFromLaptop("B", secret = false, old = false, how = "copy", held = held, earHears = true))
        held = "B"

        // Laptop sends A again -> A != held ("B"), so A is written!
        assertTrue(shouldWriteFromLaptop("A", secret = false, old = false, how = "copy", held = held, earHears = true))
    }

    @Test
    fun secretAlwaysWritesEvenWhenMatchingHeld() {
        assertTrue(
            ClipboardGate.shouldWriteFromLaptop(
                text = "hunter2",
                secret = true,
                old = false,
                how = "copy",
                held = "hunter2",
                earHears = true,
            ),
        )
    }

    @Test
    fun oldShareReplayDoesNotOverwriteClipboard() {
        assertFalse(
            ClipboardGate.shouldWriteFromLaptop(
                text = "queued note from 5 minutes ago",
                secret = false,
                old = true,
                how = "share",
                held = null,
                earHears = true,
            ),
        )
        // Fresh share (old = false) still writes clipboard.
        assertTrue(
            ClipboardGate.shouldWriteFromLaptop(
                text = "fresh share",
                secret = false,
                old = false,
                how = "share",
                held = null,
                earHears = true,
            ),
        )
    }

    @Test
    fun inboxNeverWritesClipboard() {
        assertFalse(
            ClipboardGate.shouldWriteFromLaptop(
                text = "shopping list",
                secret = false,
                old = false,
                how = "inbox",
                held = null,
                earHears = false,
            ),
        )
        assertFalse(
            ClipboardGate.shouldWriteFromLaptop(
                text = "secret inbox?",
                secret = true,
                old = false,
                how = "inbox",
                held = null,
                earHears = true,
            ),
        )
    }

    @Test
    fun earNotHearingAlwaysWritesBecauseLocalCopyCouldBeUnseen() {
        assertTrue(
            ClipboardGate.shouldWriteFromLaptop(
                text = "alpha",
                secret = false,
                old = false,
                how = "copy",
                held = "alpha",
                earHears = false,
            ),
        )
    }

    @Test
    fun webUrlValidation() {
        val valid = listOf(
            "https://trey.app",
            "http://example.com/path/to/page?x=1&y=2#section",
            "HTTP://192.168.1.25:8080/hello",
            "https://[::1]:8443/local",
            "https://example.com/" + "a".repeat(4096 - "https://example.com/".length),
        )
        for (url in valid) {
            assertTrue("expected valid: $url", isValidWebUrl(url))
            assertTrue("expected valid via object: $url", ClipboardGate.isValidWebUrl(url))
        }

        val invalid = listOf(
            "",
            "   ",
            " https://example.com",
            "https://example.com ",
            "https://example.com/with space",
            "https://example.com/with\nnewline",
            "https://example.com/with\tTab",
            "https://example.com/control\u0000char",
            "https://example.com/control\u001fchar",
            "https://example.com/control\u007fchar",
            "https://example.com\\backslash",
            "ftp://example.com/file",
            "file:///etc/passwd",
            "javascript:alert(1)",
            "data:text/html,<h1>x</h1>",
            "intent://example.com#Intent;scheme=https;end",
            "mailto:user@example.com",
            "http:example.com",
            "//example.com/protocol-relative",
            "/relative/path",
            "example.com",
            "https://",
            "https:///missing-host",
            "https://:8080/missing-host",
            "https://user:pass@example.com/secret",
            "https://user@example.com/",
            "https://@example.com/",
            "https://example.com:99999/bad-port",
            "https://example.com/" + "a".repeat(4097 - "https://example.com/".length),
            // 1025 4-byte UTF-8 emojis > 4096 UTF-8 bytes even though char length < 4096.
            "https://example.com/" + "%F0%9F%8E%89".take(0) + "🎉".repeat(1025),
        )
        for (url in invalid) {
            assertFalse("expected invalid: $url", isValidWebUrl(url))
        }
    }
}
