package app.trey.side

import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ComponentCallbacks
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.res.Configuration
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.net.Uri
import android.os.Build
import android.util.DisplayMetrics
import android.view.Display
import android.view.DragEvent
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.core.content.ContextCompat
import app.trey.BarItem
import app.trey.Copying
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.LinkState
import app.trey.R
import app.trey.Side
import app.trey.TreyBar
import app.trey.ui.Thumbs
import app.trey.ui.allowed
import app.trey.ui.fraction
import app.trey.ui.icon
import app.trey.ui.isPrivate
import app.trey.ui.openItem
import app.trey.ui.secretLine
import app.trey.ui.status
import app.trey.ui.thing
import app.trey.ui.things
import app.trey.ui.title
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import java.lang.ref.Reference

private const val ASKED = "copyingAsked"

/** The bar at the edge of the phone, over every app. Lives as long as the service it is made with. */
class SideBar(private val context: Context, private val bar: TreyBar) {
    fun start() {
        if (scope != null) return
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate).also { this.scope = it }
        started = System.currentTimeMillis()
        things.clear()
        window = windowContext()
        window.registerComponentCallbacks(configuration)
        // Exported: "unlocked" comes from the system's screens, not the system itself. Only the system may send either.
        ContextCompat.registerReceiver(
            window, screen,
            IntentFilter(Intent.ACTION_SCREEN_OFF).apply { addAction(Intent.ACTION_USER_PRESENT) },
            ContextCompat.RECEIVER_EXPORTED,
        )
        scope.launch { combine(bar.prefs, bar.health, bar.sideAway, bar.link) { _, _, _, _ -> }.collect { evaluate() } }
        scope.launch { combine(bar.items, bar.link) { items, _ -> items }.collect(::news) }
        scope.launch { bar.ringing.collect { show() } }
        scope.launch { bar.copied.collect { handle?.flash() } }
        scope.launch {
            bar.health.collect {
                if (it.copying != Copying.Ask) copyAsk = false
                if (it.copying == Copying.On) store.edit().remove(ASKED).apply()
                show()
            }
        }
    }

    fun stop() {
        val scope = scope ?: return
        this.scope = null
        scope.cancel()
        window.unregisterComponentCallbacks(configuration)
        window.unregisterReceiver(screen)
        remove()
        panel?.destroy()
        panel = null
    }

    private var scope: CoroutineScope? = null
    private lateinit var window: Context
    private val wm get() = window.getSystemService(WindowManager::class.java)
    private val store by lazy { context.getSharedPreferences("ui", Context.MODE_PRIVATE) }

    private var handle: Handle? = null
    private var panel: Panel? = null
    private lateinit var params: LayoutParams
    private var fullScreen = false
    private var heldAt: Float? = null
    private var heldSide: Side? = null

    private fun windowContext(): Context {
        if (Build.VERSION.SDK_INT < 30) return context
        val display = context.getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY)
        return context.createDisplayContext(display).createWindowContext(LayoutParams.TYPE_APPLICATION_OVERLAY, null)
    }

    // The screen

    private val screenSize: Pair<Int, Int>
        get() = if (Build.VERSION.SDK_INT >= 30) {
            wm.maximumWindowMetrics.bounds.let { it.width() to it.height() }
        } else {
            val metrics = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(metrics)
            metrics.widthPixels to metrics.heightPixels
        }

    /** Room taken by the status bar or a cutout above, the navigation bar below. */
    private val safe: Pair<Int, Int>
        get() = if (Build.VERSION.SDK_INT >= 30) {
            val insets = wm.maximumWindowMetrics.windowInsets
                .getInsetsIgnoringVisibility(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            insets.top to insets.bottom
        } else {
            // Android 10 does not tell a service: the usual heights.
            val density = window.resources.displayMetrics.density
            (32 * density).toInt() to (48 * density).toInt()
        }

    // Whether it shows

    private val configuration = object : ComponentCallbacks {
        override fun onConfigurationChanged(newConfig: Configuration) {
            panel?.closeNow()
            // Text size, density or the way the phone is held: both are made again.
            remove()
            panel?.destroy()
            panel = null
            evaluate()
        }

        @Deprecated("Deprecated in Java")
        override fun onLowMemory() {}
    }

    private fun evaluate() {
        val (width, height) = screenSize
        val wanted = bar.prefs.value.sideBar && bar.health.value.mayDraw && !bar.sideAway.value &&
            bar.link.value != LinkState.Unpaired && width < height
        if (!wanted) return remove()
        if (handle == null) add() else {
            handle?.size = bar.prefs.value.sideSize
            handle?.awayNow = bar.link.value != LinkState.Connected
            handle?.settle()
        }
    }

    private fun add() {
        val view = Handle(window, host)
        view.size = bar.prefs.value.sideSize
        view.awayNow = bar.link.value != LinkState.Connected
        params = layout(1, 1)
        if (Build.VERSION.SDK_INT >= 30) {
            view.setOnApplyWindowInsetsListener { _, insets ->
                full(!insets.isVisible(WindowInsets.Type.statusBars()))
                insets
            }
        } else {
            @Suppress("DEPRECATION")
            view.setOnSystemUiVisibilityChangeListener { full(it and View.SYSTEM_UI_FLAG_FULLSCREEN != 0) }
        }
        // Refused when the permission was just taken away.
        if (runCatching { wm.addView(view, params) }.isFailure) return
        handle = view
        show()
    }

    private fun remove() {
        // Without the handle nobody hears how a drag ends.
        ownDrag = false
        panel?.dragEnded()
        panel?.closeNow()
        handle?.let { runCatching { wm.removeViewImmediate(it) } }
        handle = null
        fullScreen = false
    }

    private fun full(on: Boolean) {
        if (fullScreen == on) return
        fullScreen = on
        val view = handle ?: return
        if (on) {
            panel?.closeNow()
            // Stays there, seen and felt by nobody, to hear when the app leaves full screen.
            params.width = 1
            params.height = 1
            params.flags = params.flags or LayoutParams.FLAG_NOT_TOUCHABLE
        } else {
            params.flags = params.flags and LayoutParams.FLAG_NOT_TOUCHABLE.inv()
        }
        runCatching { wm.updateViewLayout(view, params) }
        view.invalidate()
        view.post { view.settle() }
    }

    @SuppressLint("RtlHardcoded")
    fun layout(width: Int, height: Int) = LayoutParams(
        width, height, LayoutParams.TYPE_APPLICATION_OVERLAY,
        LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_NOT_TOUCH_MODAL or
            LayoutParams.FLAG_LAYOUT_IN_SCREEN or LayoutParams.FLAG_LAYOUT_NO_LIMITS,
        PixelFormat.TRANSLUCENT,
    ).apply {
        title = "Trey bar"
        gravity = Gravity.TOP or if (right) Gravity.RIGHT else Gravity.LEFT
        if (Build.VERSION.SDK_INT >= 30) {
            fitInsetsTypes = 0
            layoutInDisplayCutoutMode = LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
        }
        // The bar moves itself; the system must not glide it after its own fashion.
        if (Build.VERSION.SDK_INT >= 34) setCanPlayMoveAnimation(false)
    }

    private val right get() = (heldSide ?: bar.prefs.value.side) == Side.Right

    private fun centre(half: Float): Float {
        val height = screenSize.second.toFloat()
        val (top, bottom) = safe
        val wanted = heldAt ?: (bar.prefs.value.sideAt * height)
        return wanted.coerceIn(top + half, maxOf(top + half, height - bottom - half))
    }

    private val host = object : Handle.Host {
        override fun window(width: Int, height: Int, centre: Float) {
            val view = handle ?: return
            if (fullScreen) return
            val y = (centre - height / 2f).toInt()
            val gravity = Gravity.TOP or if (this@SideBar.right) Gravity.RIGHT else Gravity.LEFT
            if (params.width == width && params.height == height && params.y == y && params.gravity == gravity) return
            params.width = width
            params.height = height
            params.y = y
            params.gravity = gravity
            runCatching { wm.updateViewLayout(view, params) }
        }

        override fun centre(half: Float) = this@SideBar.centre(half)
        override val right get() = this@SideBar.right
        override val reduced get() = !android.animation.ValueAnimator.areAnimatorsEnabled()
        override val away get() = fullScreen

        override fun prepare() {
            panel().prepare()
        }

        override fun forget() {
            panel?.forget()
        }

        override fun pull(p: Float) {
            panel?.pull(p)
        }

        override fun letGo(open: Boolean) {
            if (open) panel?.open() else panel?.close()
        }

        override fun open() {
            panel().prepare()
            panel?.open()
        }

        override fun held(y: Float, x: Float) {
            heldAt = y
            heldSide = if (x > screenSize.first / 2) Side.Right else Side.Left
            handle?.settle()
        }

        override fun placed() {
            val y = heldAt
            val side = heldSide
            if (y != null && side != null) {
                val height = screenSize.second.toFloat()
                val half = (rest(bar.prefs.value.sideSize).length / 2) * window.resources.displayMetrics.density
                bar.update(bar.prefs.value.copy(side = side, sideAt = centre(half) / height))
            }
            heldAt = null
            heldSide = null
            handle?.settle()
        }

        override fun move(up: Boolean) {
            val prefs = bar.prefs.value
            bar.update(prefs.copy(sideAt = (prefs.sideAt + if (up) -0.1f else 0.1f).coerceIn(0.1f, 0.9f)))
        }

        override fun otherSide() {
            val prefs = bar.prefs.value
            bar.update(prefs.copy(side = if (prefs.side == Side.Left) Side.Right else Side.Left))
        }

        override fun tapNote(): Boolean {
            if (noteIsCopyAsk) {
                clearNote()
                bar.askCopying()
                return true
            }
            val item = arrived ?: return false
            clearNote()
            openItem(window, item)?.let { say(it) }
            return true
        }

        override fun pressButton() = bar.stopRinging()

        override fun dragNote(view: View): Boolean {
            val set = arrivedSet ?: return false
            val clip = clipOf(set) ?: return false
            ownDrag = true
            val started = drag(view, clip, picture?.second, set.title())
            if (started) clearNote() else ownDrag = false
            return started
        }

        override fun dragStarted(event: DragEvent): Boolean {
            if (ownDrag || event.localState != null || fullScreen) return false
            panel?.closeNow()
            return true
        }

        override fun dragEnded() {
            ownDrag = false
            panel?.dragEnded()
        }

        override fun drop(clip: ClipData, keep: Any?) = this@SideBar.drop(clip, keep)
    }

    private fun panel() = panel ?: Panel(window, bar, panelHost).also { panel = it }

    private val panelHost = object : Panel.Host {
        override val right get() = this@SideBar.right
        override val shape get() = handle?.shape ?: rest(bar.prefs.value.sideSize)
        override val screenHeight get() = screenSize.second
        override val safe get() = this@SideBar.safe
        override fun centre(half: Float) = this@SideBar.centre(half)
        override fun layout(width: Int, height: Int) = this@SideBar.layout(width, height)

        override fun covering(covering: Boolean) {
            handle?.hidden = covering
        }

        override fun opened() {
            unseen = false
            clearNote()
            bar.refresh()
        }

        override fun startedDrag() {
            ownDrag = true
        }

        override fun claim() = this@SideBar.claim()
    }

    // What it says

    private var started = 0L
    private var unseen = false
    private var ownDrag = false

    private class Seen(val busy: Boolean)

    private val things = HashMap<String, Seen>()
    private val mine = HashSet<String>()
    private var claimFrom = 0L
    private var claimUntil = 0L

    /** What is sent from here says so when it reaches the laptop. */
    private fun claim() {
        claimFrom = System.currentTimeMillis()
        claimUntil = claimFrom + 10_000
    }

    private var note: Note? = null
    private var noteJob: Job? = null
    private var arrivedSet: List<BarItem>? = null
    private val arrived get() = arrivedSet?.lastOrNull()
    private var picture: Pair<Uri, android.graphics.Bitmap>? = null
    private var copyAsk = false
    private val noteIsCopyAsk get() = copyAsk && !bar.ringing.value && note == null

    private fun news(items: List<BarItem>) {
        val sets = things(items)
        val now = System.currentTimeMillis()
        for (set in sets) {
            val key = set.first().thing
            val busy = set.any { it.state == ItemState.Moving || it.state == ItemState.Waiting }
            val before = things[key]
            if (before == null && now < claimUntil && set.any { it.direction == Direction.ToLaptop && it.at >= claimFrom }) mine += key
            things[key] = Seen(busy)
            if (busy) continue
            // Over before, or here since before the bar was: nothing new to say.
            if (before?.busy == false || before == null && set.all { it.at < started }) continue
            val failed = set.any { it.state == ItemState.Failed }
            val fromLaptop = set.first().direction == Direction.FromLaptop
            if (failed) unseen = true
            when {
                failed -> tell(set, 4000)
                fromLaptop -> tell(set, 4000, arrived = true)
                key in mine -> tell(set, 2000, line = "On your laptop")
            }
        }
        show()
    }

    private fun tell(set: List<BarItem>, ms: Long, arrived: Boolean = false, line: String? = null) {
        if (panel?.isOpen == true) return
        val item = set.first()
        val failed = set.any { it.state == ItemState.Failed }
        say(
            Note(set.title(), line ?: set.status(bar.link.value == LinkState.Connected, System.currentTimeMillis()), item.kind.icon, failed),
            ms, set.takeIf { arrived },
        )
        val uri = item.uri
        if (uri != null && (item.kind == Kind.Photo || item.kind == Kind.Video)) {
            scope?.launch {
                val image = Thumbs.load(context.contentResolver, uri, 160)?.asAndroidBitmap() ?: return@launch
                picture = uri to image
                if (note?.title == set.title()) {
                    note = note?.copy(picture = image)
                    show()
                }
            }
        }
    }

    private fun say(line: String, ms: Long = 3000) = say(Note(line, "", R.drawable.ic_laptop), ms)

    private fun say(next: Note, ms: Long, set: List<BarItem>? = null) {
        noteJob?.cancel()
        note = next
        arrivedSet = set
        picture = null
        noteJob = scope?.launch {
            delay(ms)
            clearNote()
        }
        show()
    }

    private fun clearNote() {
        noteJob?.cancel()
        note = null
        arrivedSet = null
        copyAsk = false
        show()
    }

    /** One thing at a time: the ringing first, then what just happened, then what waits for the owner. */
    private fun show() {
        val view = handle ?: return
        val things = things(bar.items.value).filter { set -> set.any { it.state == ItemState.Moving } }.flatten()
        val size = things.sumOf { it.size }
        val connected = bar.link.value == LinkState.Connected
        view.awayNow = !connected
        view.face = Face(
            note = when {
                bar.ringing.value -> Note("Your laptop is looking for this phone", "", R.drawable.ic_bell_ring, button = "Stop")
                note != null -> note
                copyAsk -> Note("Copying is off", "Tap to allow it", R.drawable.ic_clipboard_paste)
                else -> null
            },
            light = if (unseen) Light.Fail else if (connected) Light.Live else Light.Off,
            progress = if (things.isEmpty()) null else if (size == 0L) 0f else
                things.sumOf { if (it.state == ItemState.Done) 1.0 * it.size else 1.0 * it.fraction() * it.size }.toFloat() / size,
        )
    }

    private val screen = object : BroadcastReceiver() {
        override fun onReceive(c: Context, intent: Intent) {
            if (intent.action == Intent.ACTION_SCREEN_OFF) {
                panel?.closeNow()
                return
            }
            val asked = store.getInt(ASKED, 0)
            if (bar.health.value.copying != Copying.Ask || !bar.prefs.value.clipboardToLaptop || asked >= 3 || handle == null) return
            store.edit().putInt(ASKED, asked + 1).apply()
            copyAsk = true
            show()
            scope?.launch {
                delay(8000)
                copyAsk = false
                show()
            }
        }
    }

    // What is let go on it

    private fun drop(clip: ClipData, keep: Any?) {
        val uris = ArrayList<Uri>()
        val texts = ArrayList<String>()
        var lost = false
        for (i in 0 until clip.itemCount) {
            val item = clip.getItemAt(i)
            val uri = item.uri
            when {
                uri != null && uri.scheme == "content" -> {
                    if (context.allowed(uri) && (keep != null || readable(uri))) uris += uri else lost = true
                }
                // A dragged link.
                uri?.scheme == "http" || uri?.scheme == "https" -> texts += uri.toString()
                item.text != null -> texts += item.text.toString()
                else -> lost = true
            }
        }
        val type = clip.description.takeIf { it.mimeTypeCount == 1 }?.getMimeType(0)?.takeIf { '*' !in it }
        val text = texts.joinToString("\n")
        claim()
        when {
            uris.isNotEmpty() -> {
                // The permission to read lives as long as something holds [keep].
                bar.send(uris, type) { Reference.reachabilityFence(keep) }
            }
            text.isNotEmpty() -> if (clip.isPrivate()) say(secretLine(bar.sendSecret(text))) else bar.sendText(text)
            else -> lost = true
        }
        if (lost) say(Note("Could not read this", "Save it as a file first", R.drawable.ic_triangle_alert), 3000)
        else if (bar.link.value != LinkState.Connected && !clip.isPrivate()) say("Goes when the laptop is back", 4000)
    }

    private fun readable(uri: Uri) =
        runCatching { context.contentResolver.openAssetFileDescriptor(uri, "r")?.use { } != null }.getOrDefault(false)
}
