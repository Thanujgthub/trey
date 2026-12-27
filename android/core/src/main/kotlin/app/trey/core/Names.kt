package app.trey.core

private const val MAX_CHARS = 180
private const val MAX_BYTES = 240 // Android file names stop at 255 bytes; leave room for " (1)".
private val RESERVED = setOf("CON", "PRN", "AUX", "NUL") + (1..9).flatMap { listOf("COM$it", "LPT$it") }

fun safeName(name: String): String =
    clean(name.split('/', '\\').lastOrNull { it.isNotEmpty() }.orEmpty()).ifEmpty { "file" }

fun safeDir(dir: String): String =
    dir.split('/', '\\').map { clean(it) }.filter { it.isNotEmpty() }.joinToString("/")

// "." and ".." come out empty because trailing dots are trimmed.
private fun clean(part: String): String {
    val kept = StringBuilder()
    part.codePoints().forEach { c ->
        // 0x202A..0x202E and 0x2066..0x2069 turn the reading direction: "gpj.exe" could read as "exe.jpg".
        val bad = c < 32 || c in 127..159 || c in 0xD800..0xDFFF || c in 0x202A..0x202E || c in 0x2066..0x2069 ||
            (c < 128 && c.toChar() in "<>:\"/\\|?*")
        if (!bad) kept.appendCodePoint(c)
    }
    var name = trimEnd(kept.toString())
    if (name.substringBefore('.').trimEnd().uppercase() in RESERVED) name = "_$name"
    return shorten(name)
}

private fun trimEnd(s: String) = s.trimEnd { it == '.' || it.isWhitespace() }

private fun fits(s: String) = s.length <= MAX_CHARS && s.toByteArray(Charsets.UTF_8).size <= MAX_BYTES

private fun shorten(name: String): String {
    if (fits(name)) return name
    val dot = name.lastIndexOf('.')
    val ext = if (dot > 0 && name.length - dot <= 20) name.substring(dot) else ""
    var stem = name.dropLast(ext.length)
    while (stem.isNotEmpty() && !fits(stem + ext)) {
        stem = stem.substring(0, stem.offsetByCodePoints(stem.length, -1))
    }
    return trimEnd(stem) + ext
}
