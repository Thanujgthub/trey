package app.trey.core

import java.net.URI

private const val MAX_URL_BYTES = 4096

/**
 * Pure clipboard loop-prevention and URL validation shared by `core` and `app`.
 */
object ClipboardGate {
    fun shouldWriteFromLaptop(
        text: String,
        secret: Boolean,
        old: Boolean,
        how: String,
        held: String?,
        earHears: Boolean,
    ): Boolean = app.trey.core.shouldWriteFromLaptop(text, secret, old, how, held, earHears)

    fun isValidWebUrl(raw: String): Boolean = app.trey.core.isValidWebUrl(raw)
}

/**
 * Decides whether an incoming `text` message from the laptop should overwrite the phone's clipboard.
 */
fun shouldWriteFromLaptop(
    text: String,
    secret: Boolean,
    old: Boolean,
    how: String,
    held: String?,
    earHears: Boolean,
): Boolean = when {
    how == "inbox" -> false
    old && how == "share" -> false
    !secret && earHears && held != null && text == held -> false
    else -> true
}

/**
 * Strict validator for `link.open` URLs: absolute `http` or `https` URI with non-empty host,
 * no credentials/userInfo, no control characters, whitespace, or backslashes, and at most 4096 UTF-8 bytes.
 */
fun isValidWebUrl(raw: String): Boolean {
    if (raw.isEmpty() || raw.toByteArray(Charsets.UTF_8).size > MAX_URL_BYTES) return false
    for (i in raw.indices) {
        val c = raw[i]
        if (c.isISOControl() || c.isWhitespace() || c == '\\') return false
        if (c.isHighSurrogate()) {
            if (i + 1 >= raw.length || !raw[i + 1].isLowSurrogate()) return false
        } else if (c.isLowSurrogate()) {
            if (i == 0 || !raw[i - 1].isHighSurrogate()) return false
        }
    }
    val uri = try {
        URI(raw)
    } catch (_: Exception) {
        return false
    }
    val scheme = uri.scheme?.lowercase() ?: return false
    if (scheme != "http" && scheme != "https") return false
    if (!uri.isAbsolute || uri.isOpaque) return false
    val authority = uri.rawAuthority ?: return false
    if (uri.rawUserInfo != null || '@' in authority) return false
    val host = uri.host ?: return false
    if (host.isEmpty()) return false
    if (uri.port != -1 && uri.port !in 1..65535) return false
    return true
}
