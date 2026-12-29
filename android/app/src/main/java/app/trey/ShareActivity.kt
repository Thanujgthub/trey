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
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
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
import app.trey.ui.allowed
import app.trey.ui.count
import app.trey.ui.icon
import app.trey.ui.isPrivate
import app.trey.ui.secretLine
import app.trey.ui.status
import kotlinx.coroutines.delay
import java.lang.ref.WeakReference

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
        const val FILES = "app.trey.Files"
        const val FOLDER = "app.trey.Folder"
        private const val NOTE = "app.trey.Note"

        // The one whose file picker may still be lying around in a hidden task.
        private var picking: WeakReference<ShareActivity>? = null
    }

    private var waitingForFiles by mutableStateOf(false)
    private val files = registerForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        waitingForFiles = false
        if (uris.isEmpty()) return@registerForActivityResult finish()
        runCatching { takeUris(uris.filter { allowed(it) }.ifEmpty { throw SecurityException() }, null) }
            .onFailure { end = "Could not read this" }
    }

    private val folder = registerForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
        waitingForFiles = false
        if (uri == null) return@registerForActivityResult finish()
        if (!allowed(uri)) {
            end = "Could not read this folder"
            return@registerForActivityResult
        }
        title = "Folder"
        packing = true
        live.packFolder(uri) {
            packing = false
            if (it.isEmpty()) end = "Could not archive this folder"
            ids = it
        }
    }

    private var packing by mutableStateOf(false)
    private val live get() = (application as TreyApp).live

    // null until everything is taken over.
    private var ids by mutableStateOf<List<String>?>(null)
    private var title by mutableStateOf("Trey")
    private var kind by mutableStateOf(Kind.File)

    // How many percent of it are read. It stays 0 when that is quick.
    private var read by mutableIntStateOf(0)

    // The last line: it shows for a moment, then this closes.
    private var end by mutableStateOf<String?>(null)
    private var waitingForFocus = false

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.dark(Color.TRANSPARENT), SystemBarStyle.dark(Color.TRANSPARENT))
        super.onCreate(savedInstanceState)
        val folderPicker = componentName.className == FOLDER
        val picker = folderPicker || componentName.className == FILES
        // Recreated: what was shared is already on the bar. A picker's answer is still to come.
        if (savedInstanceState != null) {
            if (!picker) return finish()
            waitingForFiles = true
        }
        setContent { TreyTheme { Content() } }
        when {
            savedInstanceState != null -> Unit
            live.peer() == null -> end = "Open Trey to connect your laptop first"
            picker -> {
                picking?.get()?.finishAndRemoveTask()
                picking = WeakReference(this)
                waitingForFiles = true
                runCatching { if (folderPicker) folder.launch(null) else files.launch(arrayOf("*/*")) }.onFailure {
                    waitingForFiles = false
                    end = "No app opens this"
                }
            }
            componentName.className == CLIPBOARD -> waitingForFocus = true
            else -> runCatching { take(intent) }.onFailure { end = "Could not read this" }
        }
    }

    // Left is gone, except while the file picker is in front.
    override fun onStop() {
        super.onStop()
        if (!waitingForFiles && !isChangingConfigurations) finish()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || !waitingForFocus) return
        waitingForFocus = false
        runCatching {
            val clip = getSystemService(ClipboardManager::class.java).primaryClip
            val item = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)
            val uri = item?.uri?.takeIf { allowed(it) }
            val text = item?.text?.toString()
            when {
                uri != null -> takeUris(listOf(uri), null)
                text.isNullOrEmpty() -> end = "The clipboard is empty"
                clip.isPrivate() -> {
                    title = "••••••••"
                    kind = Kind.Text
                    end = secretLine(live.sendSecret(text))
                }
                else -> takeText(text)
            }
        }.onFailure { end = "Could not read this" }
    }

    private fun take(intent: Intent) {
        val selected = intent.action == Intent.ACTION_PROCESS_TEXT
        // A shared text file is a file, also under "Send as note".
        if (selected || componentName.className == NOTE && !intent.hasExtra(Intent.EXTRA_STREAM)) {
            val key = if (selected) Intent.EXTRA_PROCESS_TEXT else Intent.EXTRA_TEXT
            val text = intent.getCharSequenceExtra(key)?.toString()
            if (text.isNullOrBlank()) {
                end = "Nothing to send"
            } else {
                title = "Note"
                kind = Kind.Text
                (application as TreyApp).bar.sendNote(text)
                end = if (noteBody(text).length < text.length) "Only the first 16 KB fit in a note" else "Note queued"
            }
            return
        }
        val uris = if (intent.action == Intent.ACTION_SEND_MULTIPLE) {
            IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
        } else {
            listOfNotNull(IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java))
        }
        @Suppress("USELESS_CAST")
        val usable = uris.mapNotNull { (it as Uri?)?.takeIf { allowed(it) } }
        val text = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
        when {
            usable.isNotEmpty() -> {
                takeUris(usable, intent.type)
                if (!text.isNullOrEmpty()) live.shareText(text)
            }
            uris.isEmpty() && !text.isNullOrEmpty() -> takeText(text)
            else -> end = "Could not read this"
        }
    }

    private fun takeText(text: String) {
        title = text.trim().lineSequence().firstOrNull().orEmpty().take(60)
        kind = Kind.Text
        ids = listOf(live.shareText(text))
    }

    private fun takeUris(uris: List<Uri>, mime: String?) {
        title = if (uris.size > 1) "${uris.size} files" else "Trey"
        LinkService.hold(this, uris)
        live.share(uris, mime, { name, percent ->
            if (uris.size == 1) title = name
            read = percent
        }) {
            if (it.isEmpty()) end = "Could not read this file"
            ids = it
        }
    }

    @androidx.compose.runtime.Composable
    private fun Content() {
        // Nothing to say while the files are picked.
        if (waitingForFiles) return
        val items by live.items.collectAsStateWithLifecycle()
        val link by live.link.collectAsStateWithLifecycle()
        val wanted = remember(ids) { ids.orEmpty().toSet() }
        val mine = items.filter { it.id in wanted }
        val first = mine.lastOrNull()
        var thumb by remember { mutableStateOf<ImageBitmap?>(null) }
        var patient by remember { mutableStateOf(true) }
        LaunchedEffect(first?.uri) {
            val uri = first?.uri ?: return@LaunchedEffect
            if (first.kind == Kind.Photo || first.kind == Kind.Video) thumb = Thumbs.load(contentResolver, uri, 160)
        }
        // Still behind other things after this long: no need to stay and watch.
        LaunchedEffect(ids) {
            if (ids == null) return@LaunchedEffect
            delay(8000)
            patient = false
        }

        val failed = mine.firstOrNull { it.state == ItemState.Failed }
        val moving = mine.firstOrNull { it.state == ItemState.Moving }
        val size = mine.sumOf { it.size }
        val fraction = if (size > 0) mine.sumOf { if (it.state == ItemState.Done) it.size else it.done }.toFloat() / size else 0f
        val (status, progress) = when {
            end != null -> end!! to null
            packing -> "Making ZIP" to 0f
            ids == null -> (if (read > 0) "Getting ready, $read%" else "Sending") to read / 100f
            failed != null -> failed.status(true, 0) to null
            mine.isNotEmpty() && mine.all { it.state == ItemState.Done } -> "On your laptop" to null
            moving != null -> moving.status(true, 0) to fraction
            link != LinkState.Connected -> "Goes when the laptop is back" to null
            !patient -> "Up next" to null
            else -> "Sending" to fraction
        }
        val none = remember { MutableInteractionSource() }
        Box(Modifier.fillMaxSize().clickable(none, null, onClickLabel = "Close") { finish() }) {
            EdgeBar(
                title = if (mine.size > 1) mine.count(mine.size) else first?.name ?: title,
                status = status,
                icon = (first?.kind ?: kind).icon,
                thumb = thumb,
                progress = progress,
                onGone = {
                    if (live.peer() == null) {
                        startActivity(Intent(this@ShareActivity, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                    }
                    finish()
                },
            )
        }
    }
}
