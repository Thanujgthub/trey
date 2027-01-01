package app.trey.ui

import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import app.trey.BarItem
import app.trey.CaptureActivity
import app.trey.Kind
import app.trey.TreyBar

/** How password managers mark what they copy, on versions before the constant came (13) too. */
const val SENSITIVE = "android.content.extra.IS_SENSITIVE"

fun ClipData?.isPrivate() = this?.description?.extras?.getBoolean(SENSITIVE) == true

/** What to say about a private text after sending it. */
fun secretLine(sent: Boolean) = if (sent) "On your laptop's clipboard" else "Not sent, the laptop is away"

// Each returns the line to show in the pill, or null when there is nothing to say.

fun openItem(context: Context, item: BarItem): String? = when (item.kind) {
    Kind.Text -> copyItem(context, item)
    Kind.Link -> {
        val link = Uri.parse(item.text.orEmpty().trim()).normalizeScheme()
        // The text comes from the other device: only web links may start an activity.
        if (link.scheme == "http" || link.scheme == "https") start(context, Intent(Intent.ACTION_VIEW, link))
        else copyItem(context, item)
    }
    else -> if (item.uri == null) "Could not read this file" else {
        start(context, Intent(Intent.ACTION_VIEW).setDataAndType(item.uri, item.mime).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION))
    }
}

fun copyItem(context: Context, item: BarItem) = copyText(context, item.text.orEmpty())

fun copyText(context: Context, text: String): String? {
    // Labelled so, Trey does not take it for something new to send.
    context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Trey", text))
    // From 13 on the system says it itself.
    return if (Build.VERSION.SDK_INT < 33) "Copied" else null
}

fun share(context: Context, set: List<BarItem>): String? {
    val uris = ArrayList(set.mapNotNull { it.uri })
    val text = set.first().text
    val send = Intent(if (uris.size > 1) Intent.ACTION_SEND_MULTIPLE else Intent.ACTION_SEND)
    if (uris.isNotEmpty()) {
        val types = set.mapTo(HashSet()) { it.mime ?: "*/*" }
        val families = types.mapTo(HashSet()) { it.substringBefore('/') }
        send.type = types.singleOrNull() ?: families.singleOrNull()?.let { "$it/*" } ?: "*/*"
        if (uris.size > 1) send.putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris) else send.putExtra(Intent.EXTRA_STREAM, uris[0])
        send.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        send.clipData = ClipData.newRawUri(set.title(), uris[0]).also { clip -> uris.drop(1).forEach { clip.addItem(ClipData.Item(it)) } }
    } else {
        send.setType("text/plain").putExtra(Intent.EXTRA_TEXT, text ?: return "Could not read this file")
    }
    return start(context, Intent.createChooser(send, null))
}

/** The camera, for a photo or a scan of a page that goes to the laptop. */
fun capture(context: Context, scan: Boolean): String? =
    start(context, Intent(context, CaptureActivity::class.java).putExtra(CaptureActivity.SCAN, scan))

fun start(context: Context, intent: Intent): String? {
    // The bar at the edge is no screen of its own.
    if (context !is Activity) intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    return if (runCatching { context.startActivity(intent) }.isSuccess) null else "No app opens this"
}

/** Only other apps' content: never files of our own, never paths. */
fun Context.allowed(uri: Uri) =
    uri.scheme == "content" && uri.authority?.substringAfterLast('@')?.startsWith(packageName) == false

/** Reads the clipboard now, while the app has focus. A private text goes to [secret]. */
fun sendClipboard(
    context: Context,
    bar: TreyBar,
    secret: (String) -> String? = { secretLine(bar.sendSecret(it)) },
): String? {
    val clip = context.getSystemService(ClipboardManager::class.java).primaryClip
    val item = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)
    val uri = item?.uri
    if (uri != null && context.allowed(uri)) {
        bar.send(listOf(uri), runCatching { context.contentResolver.getType(uri) }.getOrNull())
        return null
    }
    val text = (item?.text ?: uri)?.toString()
    if (text.isNullOrEmpty()) return "The clipboard is empty"
    if (clip.isPrivate()) return secret(text)
    bar.sendText(text)
    return null
}
