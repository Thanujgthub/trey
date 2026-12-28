package app.trey.core

// What the phone has to recognise in other apps' words: a one-time code, a payment app.

private val INVISIBLE = Regex("""\p{Cf}""") // Google Messages writes U+2063 between the digits of a code
private val WORD = Regex("""(?i)\b(otp|one[- ]?time|codes?|verification|verify|password|passcode)\b|कोड|ओटीपी""")
private val OTHER_CODE = Regex("""(?i)\b(pin|zip|postal|area|promo|coupon|offer|referral|qr|country|meeting)[\s-]*$""")
private val NUMBER = Regex("""(?<![\p{L}\d+])(\d{3}[ -]\d{3}|\d{4,8})(?![\p{L}\d])""")

// Digits right beside it: part of a longer number, an amount, a date or a time.
private val MORE_BEFORE = Regex("""\d[ \-.,/:]$""")
private val MORE_AFTER = Regex("""^[ \-.,/:]\d""")
private val NOT_AFTER = Regex(
    """(?i)(\b(rs\.?|inr|usd|order|txn|ref|reference|pnr|awb|id|ending( in| with)?|a/c( no\.?)?|acct|account|card|call|dial|sms( to)?|helpline|""" +
        """jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)|[₹$€£*#])[\s:.,-]*$""",
)
private val NOT_BEFORE = Regex("""(?i)^\s*(%|(rs|inr|rupees|usd|hrs|hours|points)\b)""")
private const val NEAR = 80

/** The one-time code in a message, digits only, or null. A wrong hit is worse than a miss. */
fun codeIn(text: String): String? {
    val plain = text.take(2000).replace(INVISIBLE, "")
    val words = WORD.findAll(plain).filterNot { word ->
        word.value.startsWith("code", true) && OTHER_CODE.containsMatchIn(plain.substring(maxOf(0, word.range.first - 12), word.range.first))
    }.map { it.range }.toList()
    var best: String? = null
    var closest = NEAR + 1
    for (number in NUMBER.findAll(plain)) {
        val first = number.range.first
        val end = number.range.last + 1
        val before = plain.substring(maxOf(0, first - 24), first)
        val after = plain.substring(end, minOf(plain.length, end + 12))
        if (MORE_BEFORE.containsMatchIn(before) || MORE_AFTER.containsMatchIn(after)) continue
        if (NOT_AFTER.containsMatchIn(before) || NOT_BEFORE.containsMatchIn(after)) continue
        val gap = words.minOfOrNull { if (it.first >= end) it.first - end else first - it.last - 1 } ?: return null
        if (gap < closest) {
            closest = gap
            best = number.value.filter { it.isDigit() }
        }
    }
    return best
}

private val PAYING = setOf(
    "com.google.android.apps.nbu.paisa.user", "com.phonepe.app", "net.one97.paytm", "in.org.npci.upiapp",
    "com.csam.icici.bank.imobile", "com.sbi.lotusintouch", "com.snapwork.hdfc", "com.axis.mobile",
    "com.msf.kbank.mobile", "com.dreamplug.androidapp",
)

/** Trey keeps out of these: nothing of it is over them and the clipboard is not read. */
fun paymentApp(name: String): Boolean =
    name in PAYING || "bank" in name || name.split('.').any { it.startsWith("upi") || it.endsWith("upi") }
