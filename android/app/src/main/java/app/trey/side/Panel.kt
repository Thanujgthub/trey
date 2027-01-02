package app.trey.side

import android.annotation.SuppressLint
import android.content.Context
import android.os.Build
import android.os.SystemClock
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowInsets
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import android.window.OnBackInvokedCallback
import android.window.OnBackInvokedDispatcher
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.tween
import androidx.compose.runtime.withFrameNanos
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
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
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.asComposePath
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.changedToDown
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.AbstractComposeView
import androidx.compose.ui.platform.AndroidUiDispatcher
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.compose.ui.semantics.dismiss
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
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
import app.trey.core.EdgeBarLayout
import app.trey.ui.Black
import app.trey.ui.GlassRimArgb
import app.trey.ui.GlassTintArgb
import app.trey.ui.glassEffectsEnabled
import app.trey.ui.isReducedMotion
import app.trey.ui.TreyTheme
import app.trey.ui.closeSpring
import app.trey.ui.openSpring
import app.trey.ui.reducedMotion
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.roundToInt

internal const val PANEL_WIDTH_DP = 304f

/** The second tap of somebody used to two is not one on or beside the open bar. */
private const val SECOND_TAP = 350L

/**
 * The open bar: its own window, made at the first touch and kept warm at alpha 0 while closed
 * (View.VISIBLE so Compose RenderNodes stay valid and reopens cost < 1 frame with zero stall).
 * Removed immediately on [closeNow] (screen off, fullscreen, rotation, edge bar disabled).
 */
class Panel(private val context: Context, private val bar: TreyBar, private val host: Host) :
    LifecycleOwner, SavedStateRegistryOwner, ViewModelStoreOwner {
    interface Host {
        val right: Boolean

        /** The handle's shape right now: what the panel grows out of. */
        val shape: Shape
        val screenHeight: Int
        val screenWidth: Int
        val safe: Pair<Int, Int>
        val safeSides: Pair<Int, Int>

        /** Pixels from the top of the screen to where the navigation bar or the keyboard begins. */
        val floor: Int

        /** The keyboard covers the last [over] pixels of the panel's window. [seen]: this window is told of it at all. */
        fun keyboard(over: Int, seen: Boolean)

        /** The keyboard of the app under it is open. */
        val typing: Boolean

        /** The panel was carried to [centre] pixels from the top, and is now at the [right] edge or not. The handle keeps its height. */
        fun panelMoved(centre: Float, right: Boolean)

        /** Where the middle of the open panel goes, in pixels from the top of the screen. */
        fun panelCentre(panelHeightPx: Int): Float

        /** The middle of the handle. */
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

    // All in pixels from the top of the screen: the handle's middle, the window's top, the content's top, and where the room ends.
    private var centre by mutableStateOf(0f)
    private var above by mutableIntStateOf(0)
    private var top by mutableIntStateOf(0)
    private var floor by mutableIntStateOf(0)

    /** The content's. */
    private var height by mutableIntStateOf(0)
    private var right by mutableStateOf(false)
    private var drawn by mutableStateOf(false)
    private var sizedThisOpen = false
    private var opening by mutableIntStateOf(0)

    private var view: Root? = null
    private var params: LayoutParams? = null
    private var attached = false
    private var added = false
    private var needsFrame = false
    private var backRegistered = false
    private var asked = 0
    private var openedAt = 0L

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

    // The window had the focus since it was made ready: only then can it lose it.
    private var hadFocus = false

    init {
        saved.performRestore(null)
        lifecycle.currentState = Lifecycle.State.CREATED
        scope.launch { recomposer.runRecomposeAndApplyChanges() }
    }

    private inner class Root : AbstractComposeView(context) {
        @androidx.compose.runtime.Composable
        override fun Content() = TreyTheme { this@Panel.Content() }

        // Not a listener: Compose may put its own in that place.
        override fun dispatchApplyWindowInsets(insets: WindowInsets): WindowInsets {
            if (Build.VERSION.SDK_INT >= 30) host.keyboard(insets.getInsets(WindowInsets.Type.ime()).bottom, insets.isVisible(WindowInsets.Type.ime()))
            return super.dispatchApplyWindowInsets(insets)
        }

        // Home, another app or the shade took over.
        override fun onWindowFocusChanged(has: Boolean) {
            super.onWindowFocusChanged(has)
            if (has) hadFocus = true
            else if (hadFocus && isOpen && !host.typing && !carried && !draggedOut) close()
        }

        // Android 12 and older. From 13 on Back comes through [back].
        override fun dispatchKeyEvent(event: KeyEvent): Boolean {
            if (event.keyCode != KeyEvent.KEYCODE_BACK || !isOpen) return super.dispatchKeyEvent(event)
            if (event.action == KeyEvent.ACTION_UP && !event.isCanceled) close()
            return true
        }
    }

    private val back = if (Build.VERSION.SDK_INT >= 33) OnBackInvokedCallback { close() } else null

    private fun create() = Root().also { view ->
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
    }

    /** The bar is being pulled or opened: attaches once, then reuses the warm window at alpha 1. */
    fun prepare(touchable: Boolean = false) {
        leaving?.cancel()
        asked++
        if (!isOpen) {
            hadFocus = false
            carried = false
            // The handle may have changed edges while the window was on its way out.
            if (added) turn(host.right)
        }
        if (added) return
        val view = view ?: create().also { view = it }
        right = host.right
        from = host.shape
        val (above, below) = host.safe
        this.above = above
        val params = host.layout(((PANEL_WIDTH_DP + 4) * density).roundToInt(), host.screenHeight - above - below)
        params.y = above
        // It makes room for the keyboard itself.
        params.softInputMode = LayoutParams.SOFT_INPUT_ADJUST_NOTHING
        params.flags = params.flags or LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH
        if (touchable) {
            params.flags = params.flags and (LayoutParams.FLAG_NOT_TOUCHABLE or LayoutParams.FLAG_NOT_FOCUSABLE).inv()
            params.alpha = 1f
            touching = true
        } else {
            params.flags = params.flags or LayoutParams.FLAG_NOT_TOUCHABLE or LayoutParams.FLAG_NOT_FOCUSABLE
            // Android 12 drops touches that go through a window more solid than this.
            params.alpha = 0.79f
            touching = false
        }
        params.title = "Trey open"
        centre = host.centre(from.length / 2 * density)
        stand()
        this.params = params
        if (attached) {
            drawn = height > 0
            needsFrame = false
            if (runCatching { wm.updateViewLayout(view, params) }.isFailure) {
                attached = false
                drawn = false
                if (runCatching { wm.addView(view, params) }.isFailure) return
                attached = true
                needsFrame = true
                opening++
            }
        } else {
            drawn = false
            if (runCatching { wm.addView(view, params) }.isFailure) return
            attached = true
            needsFrame = true
            opening++
        }
        added = true
        lifecycle.currentState = Lifecycle.State.RESUMED
        syncBack(view, touchable)
        if (height > 0) cover()
    }

    private fun syncBack(view: View, on: Boolean) {
        if (Build.VERSION.SDK_INT < 33 || backRegistered == on) return
        val dispatcher = view.findOnBackInvokedDispatcher() ?: return
        if (on) {
            dispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, back!!)
            backRegistered = true
        } else {
            dispatcher.unregisterOnBackInvokedCallback(back!!)
            backRegistered = false
        }
    }

    /** Goes to its place: when it opens, and when the keyboard comes or goes. */
    fun stand() {
        floor = host.floor
        // The finger has it.
        if (carried) {
            top = kept(top)
            return
        }
        val next = kept((host.panelCentre(height) - height / 2f).roundToInt())
        // A finger may be on the header already.
        downTop += next - top
        top = next
    }

    private fun safeX(onRight: Boolean) = host.safeSides.let { (left, rightInset) -> if (onRight) rightInset else left }

    @SuppressLint("RtlHardcoded")
    private fun turn(onRight: Boolean) {
        if (right == onRight) return
        right = onRight
        val params = params ?: return
        params.gravity = Gravity.TOP or if (onRight) Gravity.RIGHT else Gravity.LEFT
        params.x = safeX(onRight)
        if (added) runCatching { wm.updateViewLayout(view, params) }
    }

    /** Between the status bar and what is at the bottom. */
    private fun kept(top: Int) = top.coerceIn(above, maxOf(above, floor - height))

    private fun measured(size: Int) {
        if (size == height) return
        // Once it is seen it only grows downwards: nothing slides away under the finger.
        val centred = !drawn || height == 0 || !sizedThisOpen
        if (added) sizedThisOpen = true
        height = size
        if (centred) stand() else top = kept(top)
        if (covering) cover()
    }

    private fun touchable(on: Boolean) {
        val view = view ?: return
        val params = params ?: return
        touching = on
        // With the focus it hears Back. ALT_FOCUSABLE_IM stays: the keyboard is still the app's under it.
        val passive = LayoutParams.FLAG_NOT_TOUCHABLE or LayoutParams.FLAG_NOT_FOCUSABLE
        val nextFlags = if (on) params.flags and passive.inv() else params.flags or passive
        // Untouchable and solid, it would swallow touches meant for the app under it.
        val nextAlpha = if (on) 1f else if (draggedOut) 0f else 0.79f
        if (params.flags != nextFlags || params.alpha != nextAlpha) {
            params.flags = nextFlags
            params.alpha = nextAlpha
            if (attached) runCatching { wm.updateViewLayout(view, params) }
        }
        syncBack(view, on)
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
        needsFrame = false
        moving?.cancel()
        if (!touching) touchable(true)
        cover()
        moving = scope.launch {
            open.snapTo(p)
            fade.snapTo(contentAlpha(p))
        }
    }

    private fun contentAlpha(p: Float) = ((p - 0.16f) / 0.56f).coerceIn(0f, 1f)

    fun open() {
        if (!added) return
        if (!isOpen) openedAt = SystemClock.uptimeMillis()
        isOpen = true
        asked++
        leaving?.cancel()
        moving?.cancel()
        val waitForFrame = needsFrame || !drawn
        needsFrame = false
        cover()
        touchable(true)
        host.opened()
        val reduced = isReducedMotion(context)
        moving = scope.launch {
            if (reduced) {
                open.snapTo(1f)
                crossFade(1f)
            } else {
                // Only on first attach: wait for initial Compose layout so frame 1 starts cleanly at t=0.
                if (waitForFrame) {
                    withFrameNanos {}
                    withFrameNanos {}
                }
                // One unified spring drives notch geometry, content slide, scale, and fade so nothing moves in two steps.
                open.animateTo(1f, androidx.compose.animation.core.spring(0.92f, 340f, 0.001f))
                fade.snapTo(1f)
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
        hadFocus = false
        moving?.cancel()
        // At once: the app under it is the owner's again.
        touchable(false)
        if (open.value > 0.9f) {
            // The handle may have moved or said something since.
            from = host.shape
            centre = host.centre(from.length / 2 * density)
        }
        val reduced = isReducedMotion(context)
        moving = scope.launch {
            if (reduced) {
                crossFade(0f)
                open.snapTo(0f)
            } else {
                // Shrinks back into whatever the handle shows at rest, with content locked to the same spring.
                open.animateTo(0f, closeSpring(0.001f))
                fade.snapTo(0f)
            }
            gone()
        }
    }

    /** At once: something is dragged, or the bar has to go. */
    fun closeNow() {
        if ((!added && !attached) || draggedOut) return
        isOpen = false
        hadFocus = false
        asked++
        moving?.cancel()
        leaving?.cancel()
        touchable(false)
        uncover()
        added = false
        needsFrame = false
        drawn = false
        sizedThisOpen = false
        lifecycle.currentState = Lifecycle.State.CREATED
        if (attached) {
            runCatching { wm.removeViewImmediate(view) }
            attached = false
        }
        backRegistered = false
        scope.launch {
            open.snapTo(0f)
            fade.snapTo(0f)
        }
    }

    private fun gone() {
        if (!added) return
        uncover()
        val before = asked
        val sleep = Runnable {
            // A finger that came back meanwhile keeps it.
            if (isOpen || !added || asked != before) return@Runnable
            added = false
            needsFrame = false
            sizedThisOpen = false
            lifecycle.currentState = Lifecycle.State.CREATED
            params?.let {
                it.alpha = 0f
                it.flags = (it.flags or LayoutParams.FLAG_NOT_TOUCHABLE or LayoutParams.FLAG_NOT_FOCUSABLE) and
                    LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH.inv()
                if (attached) runCatching { wm.updateViewLayout(view, it) }
            }
        }
        // The handle is back first, so there is no frame without a bar.
        view?.postOnAnimation { view?.postOnAnimation(sleep) } ?: sleep.run()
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
        touchable(false)
        if (attached) runCatching { wm.removeViewImmediate(view) }
        attached = false
        added = false
        backRegistered = false
        lifecycle.currentState = Lifecycle.State.DESTROYED
        viewModelStore.clear()
        recomposer.cancel()
        scope.cancel()
    }

    /** The header carries the whole panel. Screen coordinates: the window moves under the finger. */
    private fun carry(event: MotionEvent): Boolean {
        fun carryTo(y: Int, onRight: Boolean) {
            top = kept(y)
            turn(onRight)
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
                val far = EdgeBarLayout.openSideFlipPx(host.screenWidth, density)
                carryTo(downTop + dy.toInt(), if (downRight) dx > -far else dx > far)
            }
            MotionEvent.ACTION_UP -> {
                if (carried) host.panelMoved(top + height / 2f, right)
                carried = false
            }
            MotionEvent.ACTION_CANCEL -> {
                if (carried) carryTo(downTop, downRight)
                carried = false
            }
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

    /** The black as it is drawn now, in dp. */
    private fun black() = from.towards(Shape(PANEL_WIDTH_DP, height / density - 24, 28f, 12f), open.value.coerceAtLeast(0f))

    /** Its middle, in pixels from the window's top: from where the handle is to the middle of the content. */
    private fun middle(): Float {
        val start = centre - above
        return start + (top - above + height / 2f - start) * open.value.coerceIn(0f, 1f)
    }

    private fun onBlack(at: Offset, width: Int): Boolean {
        val shape = black()
        val x = if (right) width - at.x else at.x
        return x <= shape.depth * density && abs(at.y - middle()) <= (shape.length / 2 + shape.s) * density
    }

    @androidx.compose.runtime.Composable
    private fun Content() {
        val reduced = reducedMotion()
        val glass = glassEffectsEnabled()
        val path = remember { android.graphics.Path() }
        val inside = remember { android.graphics.Path() }
        val clipCompose = remember(inside) { inside.asComposePath() }
        val mirrorMatrix = remember { android.graphics.Matrix() }
        val shaderMatrix = remember { android.graphics.Matrix() }
        val glassFillShader = remember {
            android.graphics.LinearGradient(0f, 0f, 0f, 1f, GlassTintArgb, null, android.graphics.Shader.TileMode.CLAMP)
        }
        val glassRimShader = remember {
            android.graphics.LinearGradient(0f, 0f, 0f, 1f, GlassRimArgb, null, android.graphics.Shader.TileMode.CLAMP)
        }
        val fillPaint = remember { android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG) }
        val rimPaint = remember {
            android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply {
                style = android.graphics.Paint.Style.STROKE
                strokeWidth = 1f
            }
        }
        val maxHeightPx = if (host.screenHeight > host.screenWidth) {
            minOf(host.screenHeight * 0.62f, (floor - above).toFloat())
        } else {
            (floor - above).toFloat()
        }
        val most = (maxHeightPx.coerceAtLeast(0f) / density).dp
        Box(
            Modifier
                .fillMaxSize()
                .semantics {
                    paneTitle = "Trey"
                    dismiss("Close") { close(); true }
                }
                // Who sends several keeps it open.
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        var second = false
                        while (true) {
                            val event = awaitPointerEvent(PointerEventPass.Initial)
                            if (leaving?.isActive == true) sent()
                            val down = event.changes.firstOrNull { it.changedToDown() }
                            if (down != null && SystemClock.uptimeMillis() - openedAt < SECOND_TAP) second = true
                            if (second) {
                                // All of this touch: a drag would begin from a press that is taken.
                                event.changes.forEach { it.consume() }
                                if (event.changes.none { it.pressed }) second = false
                                continue
                            }
                            // Beside the black it is the same as outside the window.
                            if (down == null || onBlack(down.position, size.width)) continue
                            down.consume()
                            if (isOpen) close()
                        }
                    }
                }
                .drawWithContent {
                    if (!drawn || height == 0) return@drawWithContent
                    val shape = black()
                    val cy = middle()
                    val depthPx = (shape.depth + bump.value) * density
                    val lengthPx = shape.length * density
                    val rPx = shape.r * density
                    val sPx = shape.s * density
                    val opacity = if (reduced) fade.value else 1f
                    val alphaInt = (opacity * 255f).roundToInt().coerceIn(0, 255)
                    path.notch(cy, depthPx, lengthPx, rPx, sPx, true)
                    inside.set(path)
                    scale(if (right) -1f else 1f, 1f) {
                        drawIntoCanvas { canvas ->
                            val native = canvas.nativeCanvas
                            if (glass) {
                                val half = lengthPx / 2f
                                shaderMatrix.setScale(1f, lengthPx.coerceAtLeast(1f))
                                shaderMatrix.postTranslate(0f, cy - half)
                                glassFillShader.setLocalMatrix(shaderMatrix)
                                glassRimShader.setLocalMatrix(shaderMatrix)
                                fillPaint.shader = glassFillShader
                                fillPaint.alpha = alphaInt
                                rimPaint.shader = glassRimShader
                                rimPaint.alpha = alphaInt
                            } else {
                                fillPaint.shader = null
                                fillPaint.color = android.graphics.Color.rgb(0x15, 0x15, 0x18)
                                fillPaint.alpha = alphaInt
                                rimPaint.shader = null
                                rimPaint.color = android.graphics.Color.WHITE
                                rimPaint.alpha = (alphaInt * 0.3f).roundToInt()
                            }
                            native.drawPath(path, fillPaint)
                            path.notch(cy, depthPx - 0.5f, lengthPx - 1f, rPx, sPx, false)
                            native.drawPath(path, rimPaint)
                        }
                    }
                    if (right) {
                        mirrorMatrix.setScale(-1f, 1f, size.width / 2f, 0f)
                        inside.transform(mirrorMatrix)
                    }
                    clipPath(clipCompose) { this@drawWithContent.drawContent() }
                }
                .pointerInput(Unit) {
                    var pulled = 0f
                    detectHorizontalDragGestures(
                        onDragStart = { pulled = 0f },
                        // Back may have closed it under the finger.
                        onDragEnd = { if (isOpen) if (pulled > 60 * density) close() else open() },
                        onDragCancel = { if (isOpen) open() },
                    ) { _, by ->
                        if (!isOpen) return@detectHorizontalDragGestures
                        pulled = (pulled + if (right) by else -by).coerceAtLeast(0f)
                        pull((1 - pulled / (PANEL_WIDTH_DP * density)).coerceIn(0f, 1f))
                    }
                },
        ) {
            // Rebuilt only when the window itself is re-added (first attach or after closeNow).
            androidx.compose.runtime.key(opening) {
                Box(
                    Modifier
                        .align(if (right) androidx.compose.ui.AbsoluteAlignment.TopRight else androidx.compose.ui.AbsoluteAlignment.TopLeft)
                        .offset { IntOffset(0, top - above) }
                        .width(PANEL_WIDTH_DP.dp)
                        .heightIn(max = most)
                        .onSizeChanged { measured(it.height) }
                        .graphicsLayer {
                            if (reduced) {
                                alpha = fade.value
                                translationX = 0f
                                translationY = 0f
                                scaleX = 1f
                                scaleY = 1f
                            } else {
                                val p = open.value
                                val clamped = p.coerceIn(0f, 1f)
                                val scale = 0.90f + 0.10f * p.coerceAtLeast(0f)
                                transformOrigin = TransformOrigin(if (right) 1f else 0f, 0.5f)
                                alpha = contentAlpha(clamped)
                                translationX = (if (right) 1f else -1f) * 20.dp.toPx() * (1f - p)
                                translationY = middle() - (top - above + height / 2f)
                                scaleX = scale
                                scaleY = scale
                            }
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
