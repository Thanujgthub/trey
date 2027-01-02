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
import android.os.SystemClock
import android.util.DisplayMetrics
import android.view.Display
import android.view.DragEvent
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.View
import android.view.WindowInsets
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import android.widget.Toast
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.core.content.ContextCompat
import app.trey.BarItem
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.LinkState
import app.trey.LiveBar
import app.trey.R
import app.trey.Side
import app.trey.TreyBar
import app.trey.core.EdgeBarLayout
import app.trey.ui.Thumbs
import app.trey.ui.allowed
import app.trey.ui.capture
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
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.lang.ref.Reference

private const val SNOOZE = 10 * 60_000L
private const val MUTE = 15 * 60_000L
private const val TWICE = 10_000L

/** A note that waited longer than this for the keyboard to close is no news any more. */
private const val PATIENCE = 30_000L

/** While the keyboard is open the bar stays this high up at least, as a part of the screen. */
private const val ABOVE_KEYS = 0.3f

/** The keyboard's height is not known. */
private const val UNKNOWN = -1

/** Home or the recent apps were called: an overlay keeps the focus then, so nothing else tells. */
@Suppress("DEPRECATION")
private const val LEAVES = Intent.ACTION_CLOSE_SYSTEM_DIALOGS

/** The owner has gone on to something else by then. */
private const val STALE = 3_000L

/** The open bar stands at least this far down, where the thumb is, until it is carried elsewhere. */
private const val THUMB = 0.6f

/** The bar at the edge of the phone, over every app. Lives as long as the service it is made with. */
class SideBar(private val context: Context, private val bar: TreyBar) {
    fun start() {
        if (scope != null) return
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate).also { this.scope = it }
        started = System.currentTimeMillis()
        things.clear()
        window = windowContext()
        lastConfig = snapshot(window.resources.configuration)
        window.registerComponentCallbacks(configuration)
        // Exported: "unlocked" comes from the system's screens, not the system itself. Only the system may send these.
        // From Android 12 on, that is: before, another app could at most close the open bar.
        ContextCompat.registerReceiver(
            window, screen,
            IntentFilter(Intent.ACTION_SCREEN_OFF).apply { addAction(Intent.ACTION_USER_PRESENT); addAction(LEAVES) },
            ContextCompat.RECEIVER_EXPORTED,
        )
        scope.launch { combine(bar.prefs, bar.health, bar.sideAway, bar.link) { _, _, _, _ -> }.collect { evaluate() } }
        scope.launch { combine(bar.items, bar.link) { items, _ -> items }.collect(::news) }
        scope.launch { bar.ringing.collect { show() } }
        scope.launch { bar.copied.collect { handle?.flash() } }
        (bar as? LiveBar)?.let { live ->
            scope.launch {
                live.openAsk.collect { at ->
                    @OptIn(ExperimentalCoroutinesApi::class)
                    live.openAsk.resetReplayCache()
                    if (SystemClock.uptimeMillis() - at > STALE) return@collect
                    val (width, height) = screenSize
                    if (!EdgeBarLayout.canShowEdgeBar(width, height, window.resources.displayMetrics.density)) {
                        Toast.makeText(context, "Turn the phone upright to open the bar", Toast.LENGTH_SHORT).show()
                        return@collect
                    }
                    // The shade or a screen of Trey may still be going. Where the bar stays away, it does not open either.
                    withTimeoutOrNull(2000) {
                        while (handle?.isAttachedToWindow != true || fullScreen || bar.sideAway.value) delay(30)
                        host.open()
                    }
                }
            }
            scope.launch {
                live.captureAsk.collect { ask ->
                    if (ask == null || System.currentTimeMillis() - ask.at > PATIENCE) return@collect
                    val (title, icon) = if (ask.scan) "Laptop wants a scan" to R.drawable.ic_scan_line
                    else "Laptop wants a photo" to R.drawable.ic_camera
                    say(Note(title, "Tap to take it", icon), 8000, tap = {
                        live.captureAsk.value = null
                        capture(window, ask.scan)
                    })
                }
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

    private var handle: Handle? = null
    private var panel: Panel? = null
    private lateinit var params: LayoutParams
    private var fullScreen = false
    private var heldAt: Float? = null
    private var heldSide: Side? = null

    private var typing = false

    // How much of the screen's bottom the keyboard takes. Only the open bar's window is large enough to be told.
    private var keys = UNKNOWN

    // 0 is where the owner left it, 1 is out of the keyboard's way.
    private var lift = 0f

    private var snoozedUntil = 0L
    private var snooze: Job? = null
    private val tucked get() = System.currentTimeMillis() < snoozedUntil

    private var mutedUntil = 0L
    private var dismissed = 0L

    private fun typing(on: Boolean) {
        if (typing == on) return
        val before = handle?.let { centre(it.half(it.shape)) }
        typing = on
        lift = if (on) 1f else 0f
        if (before != null) handle?.slideFrom(before) else handle?.settle()
        if (!on) {
            keys(UNKNOWN)
            val wait = waiting ?: return
            waiting = null
            if (System.currentTimeMillis() - wait.at < PATIENCE) say(wait.note, wait.ms, wait.set, wait.tap)
        }
    }

    private fun keys(height: Int) {
        if (keys == height) return
        keys = height
        panel?.stand()
    }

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

    /** Room taken by system bars or display cutouts on the left and right edges. */
    private val safeSides: Pair<Int, Int>
        get() = if (Build.VERSION.SDK_INT >= 30) {
            val insets = wm.maximumWindowMetrics.windowInsets
                .getInsetsIgnoringVisibility(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            insets.left to insets.right
        } else {
            0 to 0
        }

    private fun safeX(onRight: Boolean = right): Int =
        safeSides.let { (left, rightInset) -> if (onRight) rightInset else left }

    // Whether it shows

    private var lastConfig: ConfigSnapshot? = null

    private fun rotation(): Int = if (Build.VERSION.SDK_INT >= 30) {
        window.display?.rotation ?: 0
    } else {
        @Suppress("DEPRECATION")
        wm.defaultDisplay.rotation
    }

    private data class ConfigSnapshot(
        val screenWidthDp: Int,
        val screenHeightDp: Int,
        val densityDpi: Int,
        val orientation: Int,
        val fontScale: Float,
        val uiModeNight: Int,
        val rotation: Int,
        val safe: Pair<Int, Int>,
        val safeSides: Pair<Int, Int>,
    ) {
        fun layoutChanged(other: ConfigSnapshot) =
            screenWidthDp != other.screenWidthDp ||
                screenHeightDp != other.screenHeightDp ||
                densityDpi != other.densityDpi ||
                orientation != other.orientation ||
                fontScale != other.fontScale ||
                rotation != other.rotation ||
                safe != other.safe ||
                safeSides != other.safeSides
    }

    private fun snapshot(config: Configuration) = ConfigSnapshot(
        screenWidthDp = config.screenWidthDp,
        screenHeightDp = config.screenHeightDp,
        densityDpi = config.densityDpi,
        orientation = config.orientation,
        fontScale = config.fontScale,
        uiModeNight = config.uiMode and Configuration.UI_MODE_NIGHT_MASK,
        rotation = rotation(),
        safe = safe,
        safeSides = safeSides,
    )

    private val configuration = object : ComponentCallbacks {
        override fun onConfigurationChanged(newConfig: Configuration) {
            val prev = lastConfig
            val next = snapshot(newConfig)
            lastConfig = next
            if (prev != null && !prev.layoutChanged(next)) {
                if (prev.uiModeNight != next.uiModeNight) handle?.invalidate()
                return
            }
            ownDrag = false
            panel?.dragEnded()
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
            bar.link.value != LinkState.Unpaired &&
            EdgeBarLayout.canShowEdgeBar(width, height, window.resources.displayMetrics.density)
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
                typing(insets.isVisible(WindowInsets.Type.ime()))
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
        // Without the handle nobody hears that the keyboard closed.
        lift = 0f
        typing = false
        keys = UNKNOWN
        heldAt = null
        heldSide = null
    }

    private fun full(on: Boolean) {
        if (fullScreen == on) return
        fullScreen = on
        val view = handle ?: return
        if (on) {
            ownDrag = false
            panel?.dragEnded()
            panel?.closeNow()
            // Stays there, seen and felt by nobody, to hear when the app leaves full screen.
            params.width = 1
            params.height = 1
            params.flags = params.flags or LayoutParams.FLAG_NOT_TOUCHABLE
            params.alpha = 0f
            runCatching { wm.updateViewLayout(view, params) }
        }
        view.invalidate()
        // Back from full screen this brings the size and the touches back, too.
        view.post { view.settle() }
    }

    @SuppressLint("RtlHardcoded")
    fun layout(width: Int, height: Int) = LayoutParams(
        width, height, LayoutParams.TYPE_APPLICATION_OVERLAY,
        // ALT_FOCUSABLE_IM beside NOT_FOCUSABLE: the window stands with the keyboard and never takes its input.
        LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_ALT_FOCUSABLE_IM or LayoutParams.FLAG_NOT_TOUCH_MODAL or
            LayoutParams.FLAG_LAYOUT_IN_SCREEN or LayoutParams.FLAG_LAYOUT_NO_LIMITS,
        PixelFormat.TRANSLUCENT,
    ).apply {
        title = "Trey bar"
        gravity = Gravity.TOP or if (right) Gravity.RIGHT else Gravity.LEFT
        x = safeX(right)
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
        val saved = bar.prefs.value.sideAt * height
        val wanted = heldAt ?: (saved + (minOf(saved, ABOVE_KEYS * height) - saved) * lift)
        return wanted.coerceIn(top + half, maxOf(top + half, height - bottom - half))
    }

    /** Where the room for the open bar ends: the navigation bar or the keyboard begins there. */
    private val floor get() = screenSize.second - maxOf(safe.second, keys)

    /** The middle of the open bar, [panelHeightPx] tall: where the owner carried it, else within the thumb's reach. */
    private fun panelCentre(panelHeightPx: Int): Float {
        val prefs = bar.prefs.value
        val half = panelHeightPx / 2f
        val least = safe.first + half
        // The keyboard is there and its height not known yet.
        if (typing && keys == UNKNOWN) return least
        return ((prefs.panelAt ?: maxOf(prefs.sideAt, THUMB)) * screenSize.second).coerceIn(least, maxOf(least, floor - half))
    }

    private fun restHalf() = (rest(bar.prefs.value.sideSize).let { it.length / 2 + it.s }) * window.resources.displayMetrics.density

    /** Keeps the bar's new place, [centre] in pixels. */
    private fun place(centre: Float, side: Side) {
        val height = screenSize.second.toFloat()
        val (top, bottom) = safe
        val half = restHalf()
        val kept = centre.coerceIn(top + half, maxOf(top + half, height - bottom - half))
        bar.update(bar.prefs.value.copy(side = side, sideAt = kept / height))
    }

    private val host = object : Handle.Host {
        override fun window(width: Int, height: Int, centre: Float, touchable: Boolean) {
            val view = handle ?: return
            if (fullScreen) return
            val y = (centre - height / 2f).toInt()
            val x = safeX(this@SideBar.right)
            val gravity = Gravity.TOP or if (this@SideBar.right) Gravity.RIGHT else Gravity.LEFT
            val flags = if (touchable) params.flags and LayoutParams.FLAG_NOT_TOUCHABLE.inv() else params.flags or LayoutParams.FLAG_NOT_TOUCHABLE
            // Android 12 drops touches that go through a window more solid than 0.8, even one of a single pixel.
            val alpha = if (!touchable) 0f else 1f
            if (params.width == width && params.height == height && params.x == x && params.y == y && params.gravity == gravity && params.flags == flags && params.alpha == alpha) return
            params.flags = flags
            params.alpha = alpha
            params.width = width
            params.height = height
            params.x = x
            params.y = y
            params.gravity = gravity
            runCatching { wm.updateViewLayout(view, params) }
        }

        override fun centre(half: Float) = this@SideBar.centre(half)
        override val right get() = this@SideBar.right
        override val reduced get() = !android.animation.ValueAnimator.areAnimatorsEnabled()
        override val away get() = fullScreen
        override val swipeOpen get() = bar.prefs.value.swipeOpen
        override val doubleTapOpen get() = bar.prefs.value.doubleTapOpen
        override val autoHide get() = bar.prefs.value.autoHideSide
        override val typing get() = this@SideBar.typing
        override val tucked get() = this@SideBar.tucked

        override fun snooze() {
            snoozedUntil = System.currentTimeMillis() + SNOOZE
            this@SideBar.snooze?.cancel()
            this@SideBar.snooze = scope?.launch {
                delay(SNOOZE)
                wake()
            }
            handle?.performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
            clearNote()
            handle?.settle()
        }

        override fun wake() {
            snoozedUntil = 0
            this@SideBar.snooze?.cancel()
            show()
            handle?.settle()
        }

        override fun dismissNote() {
            if (bar.ringing.value) return
            val now = System.currentTimeMillis()
            // Twice in a row: quiet for a while, not for good.
            if (now - dismissed < TWICE) mutedUntil = now + MUTE
            dismissed = now
            clearNote()
        }

        override fun prepare() {
            panel().prepare()
        }

        override fun pull(p: Float) {
            panel?.pull(p)
        }

        override fun letGo(open: Boolean) {
            if (open) panel?.open() else panel?.close()
        }

        override fun open() {
            panel().prepare(touchable = true)
            panel?.open()
        }

        override fun held(centre: Float, x: Float) {
            val before = this@SideBar.right
            heldAt = centre
            val width = screenSize.first
            val (safeLeft, safeRight) = safeSides
            val flip = EdgeBarLayout.closedSideFlipPx(width, window.resources.displayMetrics.density)
            val revert = flip * 0.75f
            val startRight = bar.prefs.value.side == Side.Right
            // Flip once the finger travels past the edge threshold, with hysteresis so it does not flutter there.
            heldSide = if (startRight) {
                val inward = (width - safeRight) - x
                when {
                    inward > flip -> Side.Left
                    inward < revert -> Side.Right
                    else -> heldSide ?: Side.Right
                }
            } else {
                val inward = x - safeLeft
                when {
                    inward > flip -> Side.Right
                    inward < revert -> Side.Left
                    else -> heldSide ?: Side.Left
                }
            }
            if (this@SideBar.right == before) handle?.reposition() else handle?.settle()
        }

        override fun placed() {
            val y = heldAt
            val side = heldSide
            if (y != null && side != null) place(y, side)
            heldAt = null
            heldSide = null
            handle?.settle()
        }

        override fun revert() {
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
            tap?.let {
                clearNote()
                it()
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
            // Words dragged while writing are only being moved.
            val types = event.clipDescription
            if (this@SideBar.typing && types != null && (0 until types.mimeTypeCount).all { types.getMimeType(it).startsWith("text/") }) return false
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
        override val safeSides get() = this@SideBar.safeSides
        override val floor get() = this@SideBar.floor
        override fun panelCentre(panelHeightPx: Int) = this@SideBar.panelCentre(panelHeightPx)

        override fun keyboard(over: Int, seen: Boolean) {
            // Not seen: closed, which the handle hears too, or this window stands above the keyboard now.
            if (over > 0) keys(over + this@SideBar.safe.second)
            // Seen and over nothing: it floats, and the bar may stand where it always does.
            else if (seen && this@SideBar.typing) keys(0)
        }

        override val typing get() = this@SideBar.typing

        override fun centre(half: Float) = this@SideBar.centre(half)
        override fun layout(width: Int, height: Int) = this@SideBar.layout(width, height)

        override fun covering(covering: Boolean) {
            handle?.hidden = covering
            // Closed: the next keyboard may be another one.
            if (!covering) keys = UNKNOWN
        }

        override fun opened() {
            unseen = false
            clearNote()
            bar.refresh()
        }

        override fun startedDrag() {
            ownDrag = true
        }

        override val screenWidth get() = screenSize.first

        override fun panelMoved(centre: Float, right: Boolean) {
            val height = screenSize.second
            if (height <= 0) return
            bar.update(bar.prefs.value.copy(side = if (right) Side.Right else Side.Left, panelAt = (centre / height).coerceIn(0f, 1f)))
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

    // What a tap on the note does, when it is not about a thing that arrived.
    private var tap: (() -> Unit)? = null

    private class Waiting(val note: Note, val ms: Long, val set: List<BarItem>?, val tap: (() -> Unit)?, val at: Long)

    private var waiting: Waiting? = null
    private var arrivedSet: List<BarItem>? = null
    private val arrived get() = arrivedSet?.lastOrNull()
    private var picture: Pair<Uri, android.graphics.Bitmap>? = null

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
                failed -> tell(set, 3000)
                fromLaptop -> tell(set, 3000, arrived = true)
                key in mine -> tell(set, 1200, line = "On your laptop")
            }
        }
        show()
    }

    private fun tell(set: List<BarItem>, ms: Long, arrived: Boolean = false, line: String? = null) {
        if (panel?.isOpen == true || tucked || System.currentTimeMillis() < mutedUntil) return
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
                waiting?.takeIf { it.note.title == set.title() }?.let {
                    waiting = Waiting(it.note.copy(picture = image), it.ms, it.set, it.tap, it.at)
                }
                if (note?.title == set.title()) {
                    note = note?.copy(picture = image)
                    show()
                }
            }
        }
    }

    private fun say(line: String, ms: Long = 3000) = say(Note(line, "", R.drawable.ic_laptop), ms)

    private fun say(next: Note, ms: Long, set: List<BarItem>? = null, tap: (() -> Unit)? = null) {
        // Not over somebody's typing: once the keyboard is gone.
        if (typing) {
            waiting = Waiting(next, ms, set, tap, System.currentTimeMillis())
            return
        }
        noteJob?.cancel()
        note = next
        this.tap = tap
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
        tap = null
        arrivedSet = null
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
                ownDrag = false
                panel?.dragEnded()
                panel?.closeNow()
                return
            }
            if (intent.action == LEAVES) {
                // Not for the shade: a tile closes it to open the bar.
                if (intent.getStringExtra("reason") in setOf("homekey", "recentapps") && panel?.isOpen == true) panel?.close()
                return
            }
            (bar as? LiveBar)?.expireQuiet()
            handle?.settle()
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
