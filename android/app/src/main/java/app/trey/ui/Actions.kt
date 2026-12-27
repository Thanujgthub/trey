package app.trey.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import app.trey.BarItem
import app.trey.Kind
import app.trey.TreyBar

// Each returns the line to show in the pill, or null when there is nothing to say.

fun openItem(context: Context, item: BarItem): String? = when (item.kind) {
    Kind.Text -> copyItem(context, item)
    Kind.Link -> {
        val link = Uri.parse(item.text.orEmpty().trim()).normalizeScheme()
        // The text comes from the other device: only web links may start an activity.
        if (link.scheme == "http" || link.scheme == "https") start(context, Intent(Intent.ACTION_VIEW, link))
        else copyItem(context, item)
    }
    else -> item.uri?.let {
        start(context, Intent(Intent.ACTION_VIEW).setDataAndType(it, item.mime).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION))
    } ?: "Could not read this file"
}

fun copyItem(context: Context, item: BarItem): String? {
    context.getSystemService(ClipboardManager::class.java)
        .setPrimaryClip(ClipData.newPlainText("Trey", item.text.orEmpty()))
    // From 13 on the system says it itself.
    return if (Build.VERSION.SDK_INT < 33) "Copied" else null
}

fun shareItem(context: Context, item: BarItem): String? {
    val send = Intent(Intent.ACTION_SEND)
    val uri = item.uri
    if (uri != null) {
        send.setType(item.mime ?: "*/*").putExtra(Intent.EXTRA_STREAM, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        send.clipData = ClipData.newRawUri(item.name, uri)
    } else {
        send.setType("text/plain").putExtra(Intent.EXTRA_TEXT, item.text ?: return "Could not read this file")
    }
    return start(context, Intent.createChooser(send, null))
}

fun start(context: Context, intent: Intent): String? =
    if (runCatching { context.startActivity(intent) }.isSuccess) null else "No app opens this"

/** Reads the clipboard now, while the app has focus. */
fun sendClipboard(context: Context, bar: TreyBar): String? {
    val clip = context.getSystemService(ClipboardManager::class.java).primaryClip
    val item = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)
    val uri = item?.uri
    if (uri != null && uri.scheme == "content") {
        bar.send(listOf(uri), runCatching { context.contentResolver.getType(uri) }.getOrNull())
        return null
    }
    val text = (item?.text ?: uri)?.toString()
    if (text.isNullOrEmpty()) return "The clipboard is empty"
    bar.sendText(text)
    return null
}
