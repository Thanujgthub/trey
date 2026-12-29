package app.trey.side

import android.annotation.SuppressLint
import android.content.Context
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Recomposer
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.asComposePath
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.AndroidUiDispatcher
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.compose.ui.semantics.dismiss
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.ViewModelStoreOwner
import androidx.lifecycle.setViewTreeLifecycleOwner
import androidx.lifecycle.setViewTreeViewModelStoreOwner
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.setViewTreeSavedStateRegistryOwner
import app.trey.TreyBar
import app.trey.ui.Black
import app.trey.ui.TreyTheme
import app.trey.ui.closeSpring
import app.trey.ui.openSpring
import app.trey.ui.reducedMotion
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.hypot
import kotlin.math.roundToInt

private const val WIDE = 304f

/** The open bar: its own window, made at the first touch and kept between openings, so the second one costs nothing. */
class Panel(private val context: Context, private val bar: TreyBar, private val host: Host) :
    LifecycleOwner, SavedStateRegistryOwner, ViewModelStoreOwner {
    interface Host {
        val right: Boolean

        /** The handle's shape right now: what the panel grows out of. */
        val shape: Shape
        val screenHeight: Int
        val screenWidth: Int
        val safe: Pair<Int, Int>

        /** The keyboard is open. */
        val typing: Boolean

        /** The panel was carried to [centre] pixels from the top, and is now at the [right] edge or not. */
        fun moved(centre: Float, right: Boolean)
        fun centre(half: Float): Float
        fun layout(width: Int, height: Int): LayoutParams

        /** The panel is on the screen instead of the handle. */
        fun covering(covering: Boolean)
        fun opened()
        fun startedDrag()

        /** Something is about to be sent from here. */
        fun claim()
    }

    override val lifecycle = LifecycleRegistry(this)
    private val saved = SavedStateRegistryController.create(this)
    override val savedStateRegistry get() = saved.savedStateRegistry
    override val viewModelStore = ViewModelStore()

    private val scope = CoroutineScope(AndroidUiDispatcher.CurrentThread)
    // Its own, not the window's: that one ends when the window goes.
    private val recomposer = Recomposer(scope.coroutineContext)
    private val wm get() = context.getSystemService(WindowManager::class.java)
    private val density get() = context.resources.displayMetrics.density

    private val open = Animatable(0f)
    private val fade = Animatable(0f)
    private val bump = Animatable(0f)
    private var from by mutableStateOf(Shape(0f, 0f, 0f, 0f))
    private var centre by mutableStateOf(0f)
    private var top by mutableIntStateOf(0)
    private var height = 0
    private var right by mutableStateOf(false)
    private var drawn by mutableStateOf(false)
    private var opening by mutableIntStateOf(0)

    private var view: ComposeView? = null
    private var params: LayoutParams? = null
    private var added = false
    private var asked = 0

    /** Open or on the way there. */
    var isOpen = false
        private set
    private var moving: Job? = null
    private var leaving: Job? = null
    private var draggedOut = false
    private var touching = false

    // The handle is to go, and it has been asked to.
    private var covering = false
    private var covered = false

    // Where a carry by the header started, and where the window was then.
    private var downX = 0f
    private var downY = 0f
    private var downTop = 0
    private var downRight = false
    private var carried = false

    init {
        saved.performRestore(null)
        lifecycle.currentState = Lifecycle.State.CREATED
        scope.launch { recomposer.runRecomposeAndApplyChanges() }
    }

    private fun create() = ComposeView(context).also { view ->
        view.setViewTreeLifecycleOwner(this)
        view.setViewTreeSavedStateRegistryOwner(this)
        view.setViewTreeViewModelStoreOwner(this)
        view.setParentCompositionContext(recomposer)
        view.setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnLifecycleDestroyed(this))
        @SuppressLint("ClickableViewAccessibility")
        view.setOnTouchListener { _, event ->
            if (event.actionMasked == MotionEvent.ACTION_OUTSIDE) close()
            false
        }
        view.setContent { TreyTheme { Content() } }
    }

    /** The bar is being pulled or opened: the window is added, unseen and untouchable, to be ready. */
    fun prepare() {
        leaving?.cancel()
        asked++
        if (added) return
        val view = view ?: create().also { view = it }
        right = host.right
        from = host.shape
        drawn = false
        val params = host.layout(((WIDE + 4) * density).roundToInt(), LayoutParams.WRAP_CONTENT)
        params.flags = params.flags or LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH or LayoutParams.FLAG_NOT_TOUCHABLE
        params.title = "Trey open"
        // Android 12 drops touches that go through a window more solid than this.
        params.alpha = 0.8f
        touching = false
        centre = host.centre(from.length / 2 * density)
        place(params, true)
        this.params = params
        if (runCatching { wm.addView(view, params) }.isFailure) return
        added = true
        lifecycle.currentState = Lifecycle.State.RESUMED
        opening++
    }

    private fun place(params: LayoutParams, centred: Boolean) {
        val (above, below) = host.safe
        // Out of the keyboard's way: as high as there is room.
        val wanted = if (host.typing) above else if (centred) (centre - height / 2f).toInt() else top
        top = wanted.coerceIn(above, maxOf(above, host.screenHeight - below - height))
        params.y = top
    }

    private fun measured(size: Int) {
        if (size == height) return
        // Once it is seen it only grows downwards: nothing slides away under the finger.
        val centred = !drawn || height == 0
        height = size
        val view = view ?: return
        val params = params ?: return
        place(params, centred)
        if (added) view.post { if (added) runCatching { wm.updateViewLayout(view, params) } }
        if (covering) cover()
    }

    private fun touchable(on: Boolean) {
        val view = view ?: return
        val params = params ?: return
        touching = on
        params.flags = if (on) params.flags and LayoutParams.FLAG_NOT_TOUCHABLE.inv() else params.flags or LayoutParams.FLAG_NOT_TOUCHABLE
        // Untouchable and solid, it would swallow touches meant for the app under it.
        params.alpha = if (on) 1f else if (draggedOut) 0f else 0.8f
        if (added) runCatching { wm.updateViewLayout(view, params) }
    }

    /** Two frames later the panel stands there and the handle can go. */
    private fun cover() {
        drawn = true
        covering = true
        // Not measured yet: it would leave no bar at all. Comes back here once it is.
        if (covered || height == 0) return
        covered = true
        view?.postOnAnimation { view?.postOnAnimation { if (covered) host.covering(true) } }
    }

    private fun uncover() {
        covering = false
        covered = false
        host.covering(false)
    }

    fun pull(p: Float) {
        if (!added) return
        // Keeps a window that was on its way out.
        asked++
        moving?.cancel()
        if (!touching) touchable(true)
        cover()
        moving = scope.launch {
            open.snapTo(p)
            fade.snapTo(((p - 0.35f) / 0.5f).coerceIn(0f, 1f))
        }
    }

    fun open() {
        if (!added) return
        isOpen = true
        asked++
        leaving?.cancel()
        moving?.cancel()
        cover()
        touchable(true)
        host.opened()
        val reduced = !android.animation.ValueAnimator.areAnimatorsEnabled()
        moving = scope.launch {
            if (reduced) {
                open.snapTo(1f)
                crossFade(1f)
            } else {
                launch { delay(50); fade.animateTo(1f, tween(140)) }
                open.animateTo(1f, openSpring(0.001f))
            }
        }
    }

    // The animator does not move while animations are off: stepped by hand.
    private suspend fun crossFade(to: Float) {
        val start = fade.value
        repeat(10) {
            fade.snapTo(start + (to - start) * (it + 1) / 10f)
            delay(16)
        }
    }

    fun close() {
        if (!added) return
        isOpen = false
        moving?.cancel()
        // At once: the app under it is the owner's again.
        touchable(false)
        val reduced = !android.animation.ValueAnimator.areAnimatorsEnabled()
        moving = scope.launch {
            if (reduced) {
                crossFade(0f)
                open.snapTo(0f)
            } else {
                // Shrinks back into whatever the handle shows at rest.
                launch { fade.animateTo(0f, tween(80)) }
                open.animateTo(0f, closeSpring(0.001f))
            }
            gone()
        }
    }

    /** At once: something is dragged, or the bar has to go. */
    fun closeNow() {
        if (!added || draggedOut) return
        isOpen = false
        asked++
        moving?.cancel()
        leaving?.cancel()
        touchable(false)
        uncover()
        added = false
        drawn = false
        lifecycle.currentState = Lifecycle.State.CREATED
        runCatching { wm.removeViewImmediate(view) }
        scope.launch {
            open.snapTo(0f)
            fade.snapTo(0f)
        }
    }

    private fun gone() {
        if (!added) return
        uncover()
        val before = asked
        val remove = Runnable {
            // A finger that came back meanwhile keeps it.
            if (isOpen || !added || asked != before) return@Runnable
            added = false
            drawn = false
            lifecycle.currentState = Lifecycle.State.CREATED
            runCatching { wm.removeViewImmediate(view) }
        }
        // The handle is back first, so there is no frame without a bar.
        view?.postOnAnimation { view?.postOnAnimation(remove) } ?: remove.run()
    }

    /** Out of the way, but the window has to live until the drag ends. */
    private fun dragOut() {
        host.startedDrag()
        draggedOut = true
        isOpen = false
        moving?.cancel()
        touchable(false)
        uncover()
    }

    fun dragEnded() {
        if (!draggedOut) return
        draggedOut = false
        scope.launch {
            open.snapTo(0f)
            fade.snapTo(0f)
        }
        gone()
    }

    fun destroy() {
        if (added) runCatching { wm.removeViewImmediate(view) }
        added = false
        lifecycle.currentState = Lifecycle.State.DESTROYED
        viewModelStore.clear()
        recomposer.cancel()
        scope.cancel()
    }

    /** The header carries the whole panel. Screen coordinates: the window moves under the finger. */
    @SuppressLint("RtlHardcoded")
    private fun carry(event: MotionEvent): Boolean {
        val view = view ?: return false
        val params = params ?: return false
        fun stand(y: Int, onRight: Boolean) {
            val (above, below) = host.safe
            top = y.coerceIn(above, maxOf(above, host.screenHeight - below - height))
            right = onRight
            params.y = top
            params.gravity = Gravity.TOP or if (onRight) Gravity.RIGHT else Gravity.LEFT
            if (added) runCatching { wm.updateViewLayout(view, params) }
        }
        val dx = event.rawX - downX
        val dy = event.rawY - downY
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                downX = event.rawX
                downY = event.rawY
                downTop = top
                downRight = right
                carried = false
            }
            MotionEvent.ACTION_MOVE -> {
                if (!carried && hypot(dx, dy) < ViewConfiguration.get(context).scaledTouchSlop) return true
                carried = true
                val far = host.screenWidth * 0.35f
                stand(downTop + dy.toInt(), if (downRight) dx > -far else dx > far)
            }
            MotionEvent.ACTION_UP -> if (carried) {
                centre = top + height / 2f
                host.moved(centre, right)
            }
            MotionEvent.ACTION_CANCEL -> if (carried) stand(downTop, downRight)
        }
        return true
    }

    private fun sent() {
        leaving?.cancel()
        leaving = scope.launch {
            delay(1500)
            close()
        }
    }

    @androidx.compose.runtime.Composable
    private fun Content() {
        val reduced = reducedMotion()
        val path = remember { android.graphics.Path() }
        val most = (host.screenHeight * 0.62f / density).dp
        Box(
            Modifier
                .width((WIDE + 4).dp)
                .onSizeChanged { measured(it.height) }
                .semantics {
                    paneTitle = "Trey"
                    dismiss("Close") { close(); true }
                }
                // Who sends several keeps it open.
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        while (true) {
                            awaitPointerEvent(PointerEventPass.Initial)
                            if (leaving?.isActive == true) sent()
                        }
                    }
                }
                .drawWithContent {
                    if (!drawn) return@drawWithContent
                    val p = open.value
                    val tall = size.height / density
                    val shape = from.towards(Shape(WIDE, tall - 24, 28f, 12f), p)
                    // From where the handle is to the middle of this window.
                    val cy = (centre - top) + (size.height / 2 - (centre - top)) * p.coerceIn(0f, 1f)
                    fun outline(closed: Boolean, inset: Float) = path.notch(
                        cy, (shape.depth + bump.value) * density - inset, shape.length * density - 2 * inset,
                        shape.r * density, shape.s * density, closed,
                    ).asComposePath()
                    scale(if (right) -1f else 1f, 1f) {
                        drawPath(outline(true, 0f), Black, alpha = if (reduced) fade.value else 1f)
                        drawPath(
                            outline(false, 0.5f), androidx.compose.ui.graphics.Color.White, alpha = 0.13f * if (reduced) fade.value else 1f,
                            style = Stroke(1f),
                        )
                    }
                    val inside = android.graphics.Path(path.notch(cy, shape.depth * density, shape.length * density, shape.r * density, shape.s * density, true))
                    if (right) inside.transform(android.graphics.Matrix().apply { setScale(-1f, 1f, size.width / 2, 0f) })
                    clipPath(inside.asComposePath()) { this@drawWithContent.drawContent() }
                }
                .pointerInput(Unit) {
                    var pulled = 0f
                    detectHorizontalDragGestures(
                        onDragStart = { pulled = 0f },
                        onDragEnd = { if (pulled > 60 * density) close() else open() },
                        onDragCancel = { open() },
                    ) { _, by ->
                        pulled = (pulled + if (right) by else -by).coerceAtLeast(0f)
                        pull((1 - pulled / (WIDE * density)).coerceIn(0f, 1f))
                    }
                },
        ) {
            // A window that was taken away has lost what was drawn in it: the content is laid out afresh.
            androidx.compose.runtime.key(opening) {
                Box(
                    Modifier
                        .align(if (right) androidx.compose.ui.AbsoluteAlignment.TopRight else androidx.compose.ui.AbsoluteAlignment.TopLeft)
                        .width(WIDE.dp)
                        .heightIn(max = most)
                        .graphicsLayer {
                            alpha = fade.value
                            translationY = if (reduced) 0f else 6.dp.toPx() * (1 - fade.value)
                        }
                        .padding(vertical = 12.dp),
                ) {
                    PanelContent(
                        bar, right,
                        close = ::close,
                        claim = host::claim,
                        sent = ::sent,
                        takeBump = { scope.launch { bump.animateTo(4f, tween(90, easing = FastOutLinearInEasing)); bump.animateTo(0f, closeSpring()) } },
                        dragOut = ::dragOut,
                        carry = ::carry,
                    )
                }
            }
        }
    }
}
