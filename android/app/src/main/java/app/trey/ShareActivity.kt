package app.trey

import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.ImageBitmap
import androidx.core.content.IntentCompat
import androidx.core.content.pm.ShortcutInfoCompat
import androidx.core.content.pm.ShortcutManagerCompat
import androidx.core.graphics.drawable.IconCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.ui.EdgeBar
import app.trey.ui.Thumbs
import app.trey.ui.TreyTheme
import app.trey.ui.count
import app.trey.ui.icon
import app.trey.ui.status
import kotlinx.coroutines.delay

private const val SHORTCUT = "laptop"

/** The laptop itself in the share sheet. */
fun publishShortcut(context: Context, laptop: String) {
    val shortcut = ShortcutInfoCompat.Builder(context, SHORTCUT)
        .setShortLabel(laptop)
        .setIcon(IconCompat.createWithResource(context, R.mipmap.ic_launcher))
        .setIntent(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_VIEW))
        .setCategories(setOf("app.trey.category.LAPTOP"))
        .setLongLived(true)
        .build()
    runCatching { ShortcutManagerCompat.pushDynamicShortcut(context, shortcut) }
}

fun removeShortcut(context: Context) {
    runCatching { ShortcutManagerCompat.removeLongLivedShortcuts(context, listOf(SHORTCUT)) }
}

/** The small bar out of the top edge while something shared from elsewhere goes to the laptop. */
class ShareActivity : ComponentActivity() {
    companion object {
        /** A second name for this screen that only Trey itself can start: others must not send the clipboard. */
        const val CLIPBOARD = "app.trey.Clipboard"
    }

    private val live get() = (application as TreyApp).live

    // null until everything is taken over.
    private var ids by mutableStateOf<List<String>?>(null)
    private var title by mutableStateOf("Trey")
    private var problem by mutableStateOf<String?>(null)
    private var waitingForFocus = false
    private var hidden = false

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.dark(Color.TRANSPARENT), SystemBarStyle.dark(Color.TRANSPARENT))
        super.onCreate(savedInstanceState)
        // Recreated: what was shared is already on the bar.
        if (savedInstanceState != null) return finish()
        setContent { TreyTheme { Content() } }
        when {
            live.peer() == null -> problem = "Open Trey to connect your laptop first"
            componentName.className == CLIPBOARD -> waitingForFocus = true
            else -> runCatching { take(intent) }.onFailure { problem = "Could not read this" }
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || !waitingForFocus) return
        waitingForFocus = false
        runCatching {
            val clip = getSystemService(ClipboardManager::class.java).primaryClip
            val item = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)
            val uri = item?.uri?.takeIf(::allowed)
            val text = item?.text?.toString()
            when {
                uri != null -> takeUris(listOf(uri), null)
                !text.isNullOrEmpty() -> takeText(text)
                else -> problem = "The clipboard is empty"
            }
        }.onFailure { problem = "Could not read this" }
    }

    /** Only other apps' content: never files of our own, never paths. */
    private fun allowed(uri: Uri) =
        uri.scheme == "content" && uri.authority?.substringAfter('@')?.startsWith(packageName) == false

    private fun take(intent: Intent) {
        if (intent.action == Intent.ACTION_PROCESS_TEXT) {
            val text = intent.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)?.toString()
            return if (text.isNullOrEmpty()) problem = "Nothing to send" else takeText(text)
        }
        val uris = if (intent.action == Intent.ACTION_SEND_MULTIPLE) {
            IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
        } else {
            listOfNotNull(IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java))
        }
        @Suppress("USELESS_CAST")
        val usable = uris.mapNotNull { (it as Uri?)?.takeIf(::allowed) }
        val text = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
        when {
            usable.isNotEmpty() -> takeUris(usable, intent.type)
            uris.isEmpty() && !text.isNullOrEmpty() -> takeText(text)
            else -> problem = "Could not read this"
        }
    }

    private fun takeText(text: String) {
        title = text.trim().lineSequence().firstOrNull().orEmpty().take(60)
        ids = listOf(live.shareText(text))
    }

    private fun takeUris(uris: List<Uri>, mime: String?) {
        title = if (uris.size > 1) "${uris.size} files" else "Trey"
        live.share(uris, mime) {
            if (it.isEmpty()) problem = "Could not read this file"
            ids = it
            if (hidden) finish()
        }
    }

    /** A tap outside: gone at once, but alive until the copies are made. */
    private fun leave() {
        if (ids != null || problem != null || waitingForFocus) return finish()
        hidden = true
        moveTaskToBack(true)
    }

    @androidx.compose.runtime.Composable
    private fun Content() {
        val items by live.items.collectAsStateWithLifecycle()
        val link by live.link.collectAsStateWithLifecycle()
        val mine = items.filter { it.id in ids.orEmpty() }
        val first = mine.lastOrNull()
        var thumb by remember { mutableStateOf<ImageBitmap?>(null) }
        var patient by remember { mutableStateOf(true) }
        LaunchedEffect(first?.uri) {
            val uri = first?.uri ?: return@LaunchedEffect
            if (first.kind == Kind.Photo || first.kind == Kind.Video) thumb = Thumbs.load(contentResolver, uri, 160)
        }
        // Still behind other things after this long: no need to stay and watch.
        LaunchedEffect(ids) {
            delay(8000)
            patient = false
        }

        val failed = mine.firstOrNull { it.state == ItemState.Failed }
        val moving = mine.firstOrNull { it.state == ItemState.Moving }
        val size = mine.sumOf { it.size }
        val fraction = if (size > 0) mine.sumOf { if (it.state == ItemState.Done) it.size else it.done }.toFloat() / size else 0f
        val (status, progress) = when {
            problem != null -> problem!! to null
            ids == null -> "Sending" to 0f
            failed != null -> failed.status(true, 0) to null
            mine.isNotEmpty() && mine.all { it.state == ItemState.Done } -> "On your laptop" to null
            moving != null -> moving.status(true, 0) to fraction
            link != LinkState.Connected -> "Goes when the laptop is back" to null
            !patient -> "Up next" to null
            else -> "Sending" to fraction
        }
        val none = remember { MutableInteractionSource() }
        Box(Modifier.fillMaxSize().clickable(none, null, onClickLabel = "Close") { leave() }) {
            EdgeBar(
                title = if (mine.size > 1) mine.count(mine.size) else first?.name ?: title,
                status = status,
                icon = (first?.kind ?: Kind.File).icon,
                thumb = thumb,
                progress = progress,
                onGone = {
                    if (live.peer() == null) startActivity(Intent(this@ShareActivity, MainActivity::class.java))
                    if (ids == null && problem == null) leave() else finish()
                },
            )
        }
    }
}
