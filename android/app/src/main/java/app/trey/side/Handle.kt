package app.trey.side

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapShader
import android.graphics.Canvas
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.drawable.Drawable
import android.os.Build
import android.text.Layout
import android.text.StaticLayout
import android.text.TextPaint
import android.text.TextUtils
import android.util.TypedValue
import android.view.ContentInfo
import android.view.Choreographer
import android.view.DragEvent
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.VelocityTracker
import android.view.View
import android.view.ViewConfiguration
import android.view.accessibility.AccessibilityNodeInfo
import androidx.core.view.ViewCompat
import app.trey.R
import app.trey.SideSize
import app.trey.ui.Black
import app.trey.ui.Fail
import app.trey.ui.Fill1
import app.trey.ui.Fill2
import app.trey.ui.Ink
import app.trey.ui.Ink2
import app.trey.ui.Ink3
import app.trey.ui.Live
import androidx.compose.ui.graphics.toArgb
import kotlin.math.abs
import kotlin.math.roundToInt

/** What the bar says when it comes out by itself. */
data class Note(
    val title: String,
    val status: String,
    val icon: Int,
    val failed: Boolean = false,
    val picture: Bitmap? = null,
    /** A button at the end. */
    val button: String? = null,
)

enum class Light { Live, Off, Fail }

/** Everything the handle shows, decided by [SideBar]. */
data class Face(
    val note: Note? = null,
    val light: Light = Light.Off,
    /** 0 to 1 while something moves. */
    val progress: Float? = null,
)

private const val DOUBLE_TAP = 350L

/** Longer than a finger rests before it swipes Back. */
private val HOLD = maxOf(400L, ViewConfiguration.getLongPressTimeout().toLong())
private const val SLIDE = 180L
private const val HOVER = 150L
private const val IDLE = 5000L

/** A new note is not there to be hit by a tap that was meant for the app under it. */
private const val NEW_NOTE = 350L

/** The window that is always there: rest, moving along, live, drop. A plain Canvas, so it costs nothing while nothing happens. */
@SuppressLint("ViewConstructor")
class Handle(context: Context, private val host: Host) : View(context) {
    interface Host {
        /** The window has to be at least this large, in pixels, with its middle at [centre] of the screen's height. Not [touchable]: every touch goes to the app under it. */
        fun window(width: Int, height: Int, centre: Float, touchable: Boolean)

        /** Where the middle of something [half] as long goes (its shoulders included), kept inside the safe area. */
        fun centre(half: Float): Float
        val right: Boolean
        val reduced: Boolean
        val away: Boolean

        /** The owner wants the pull from the edge too: the system's back swipe then stays off the bar's middle. */
        val swipeOpen: Boolean

        /** Two taps open it, not one. */
        val doubleTapOpen: Boolean

        /** Nothing is at the edge until something is dragged or has to be said. */
        val autoHide: Boolean

        /** The keyboard is open. */
        val typing: Boolean

        /** Snoozed by a flick. */
        val tucked: Boolean
        fun snooze()
        fun wake()
        fun dismissNote()

        /** A pull has begun: the panel gets ready. */
        fun prepare()
        fun pull(p: Float)
        fun letGo(open: Boolean)
        fun open()
        /** The bar is moved: its middle goes to [centre], the finger is at [x]. */
        fun held(centre: Float, x: Float)
        fun placed()

        /** The move was called off: back to where it was. */
        fun revert()
        fun tapNote(): Boolean
        fun pressButton()
        fun dragNote(view: View): Boolean
        fun move(up: Boolean)
        fun otherSide()
        fun dragStarted(event: DragEvent): Boolean
        fun dragEnded()
        fun drop(clip: ClipData, keep: Any?)
    }

    var size = SideSize.Medium
        set(value) {
            if (field == value) return
            field = value
            settle()
        }

    var face = Face()
        set(value) {
            if (field == value) return
            val before = field.note
            field = value
            stir()
            // Its picture comes a moment later: no reason to begin again.
            if (before?.copy(picture = null) != value.note?.copy(picture = null)) {
                lastTap = 0
                if (value.note != null) {
                    noteAt = now()
                    shown = value.note
                    fade = 0f
                    fadeFrom = now() + 50
                    contentDescription = "${value.note.title}, ${value.note.status}"
                    accessibilityLiveRegion = ACCESSIBILITY_LIVE_REGION_POLITE
                } else {
                    contentDescription = "Trey"
                    accessibilityLiveRegion = ACCESSIBILITY_LIVE_REGION_NONE
                }
                settle()
            } else {
                shown = value.note
                invalidate()
            }
        }

    /** The panel stands in for it. */
    var hidden = false
        set(value) {
            field = value
            invalidate()
        }

    private enum class State { Rest, Held, Note, Peek, Drop, Tucked, Typing, Ghost }

    private var state = State.Rest
    private var shown: Note? = null

    private fun dp(v: Float) = v * resources.displayMetrics.density
    private fun sp(v: Float) = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, v, resources.displayMetrics)

    private val depth = Spring(rest(size).depth)
    private val length = Spring(rest(size).length)
    private val radius = Spring(rest(size).r)
    private val shoulder = Spring(rest(size).s)
    private val springs = arrayOf(depth, length, radius, shoulder)

    private var fade = 0f
    private var fadeFrom = 0L
    private var leaveFrom = 0L
    private var lightFrom = 0L
    private var noteAt = 0L
    private var lastTap = 0L
    private var dim = false
    private var last = 0L
    private var posted = false
    private var started = false

    private fun now() = android.os.SystemClock.uptimeMillis()

    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val stroke = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = 1f }
    private val title = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private val status = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private val path = Path()
    private val inside = Path()
    private val mirror = Matrix()
    private val shaderMatrix = Matrix()
    private val box = RectF()
    private val well = RectF()
    private val button = RectF()
    private val at = IntArray(2)
    private val icons = HashMap<Int, Drawable>()
    private var cachedNote: Note? = null
    private var cachedLaid: Laid? = null
    private var cachedFontScale = 0f
    private var cachedBitmap: Bitmap? = null
    private var cachedShader: BitmapShader? = null
    private var cachedWordsAway = false
    private var cachedWordsFont = 0f
    private var cachedWords: Words? = null

    init {
        contentDescription = "Trey"
        isClickable = true
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_YES
        title.typeface = android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL)
        ViewCompat.addAccessibilityAction(this, "Move up") { _, _ -> host.move(true); true }
        ViewCompat.addAccessibilityAction(this, "Move down") { _, _ -> host.move(false); true }
        ViewCompat.addAccessibilityAction(this, "Other edge") { _, _ -> host.otherSide(); true }
        ViewCompat.addAccessibilityAction(this, "Snooze for 10 minutes") { _, _ -> host.snooze(); true }
        ViewCompat.addAccessibilityAction(this, "Dismiss") { _, _ -> host.dismissNote(); true }
        // Also what a screen reader does: it opens at once, also while snoozed.
        setOnClickListener { if (face.note == null || !host.tapNote()) host.open() }
        if (Build.VERSION.SDK_INT >= 31) {
            setOnReceiveContentListener(arrayOf("image/*", "video/*", "audio/*", "text/*", "application/*")) { _, payload ->
                received = payload
                null
            }
        }
    }

    override fun getAccessibilityClassName(): CharSequence = "android.widget.Button"

    override fun onInitializeAccessibilityNodeInfo(info: AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(info)
        if (face.note?.button != null) info.addAction(AccessibilityNodeInfo.AccessibilityAction(AccessibilityNodeInfo.ACTION_DISMISS, face.note?.button))
    }

    override fun performAccessibilityAction(action: Int, arguments: android.os.Bundle?): Boolean {
        if ((action == AccessibilityNodeInfo.ACTION_DISMISS || action == AccessibilityNodeInfo.ACTION_CLICK) && face.note?.button != null) {
            host.pressButton()
            return true
        }
        return super.performAccessibilityAction(action, arguments)
    }

    // What shape, how large the window

    private fun target(state: State): Shape {
        val rest = rest(size)
        return when (state) {
            State.Rest -> rest
            State.Held -> Shape(rest.depth + 3, rest.length + 12, rest.r + 2, rest.s + 1)
            State.Note -> noteShape()
            State.Peek -> peek
            State.Drop -> Shape(104f, dropLength(), 28f, 12f)
            State.Tucked -> tucked
            State.Typing -> typing
            State.Ghost -> ghost
        }
    }

    /** Half of what a shape takes along the edge, in pixels: the one measure for placing, drawing and saving. */
    fun half(shape: Shape) = dp(shape.length / 2 + shape.s)

    private fun current() = Shape(depth.value, length.value, radius.value, shoulder.value)

    /** What is on the screen now, for the panel to grow from. */
    val shape get() = current()

    /** The window for a shape, in pixels: what is drawn and what feels the finger. */
    private fun window(state: State, shape: Shape): Pair<Float, Float> = when (state) {
        // Slim: what it covers is taken from the app under it.
        State.Rest, State.Tucked, State.Typing -> dp((shape.depth + 7f).coerceIn(13f, 17f)) to dp(shape.length + 12)
        State.Held -> dp(shape.depth + 14) to dp(shape.length + 24)
        State.Ghost -> 1f to 1f
        State.Note -> dp(shape.depth + 2) to dp(shape.length + 2 * shape.s + 4)
        State.Peek -> dp(48f) to dp(peek.length + 64)
        State.Drop -> dp(122f) to dp(dropLength() + 24 + 4)
    }

    private val wanted get() = when {
        dragging -> if (over) State.Drop else State.Peek
        holding -> State.Held
        face.note != null -> State.Note
        host.autoHide -> State.Ghost
        host.tucked -> State.Tucked
        host.typing -> State.Typing
        else -> State.Rest
    }

    /** Something happens: the line is bright again, and dims after a while of nothing. */
    private fun stir() {
        removeCallbacks(idle)
        dim = false
        postDelayed(idle, IDLE)
    }

    private val idle = Runnable {
        dim = true
        invalidate()
    }

    /** Only with "Swipe to open" an inward swipe is the bar's: otherwise it is the system's Back, and nothing else. */
    private val swipes get() = host.swipeOpen && !host.autoHide && !host.typing

    private fun exclude() {
        val next = if (!swipes || (state != State.Rest && state != State.Tucked) || width <= 0 || height <= 0) {
            emptyList()
        } else if (slideFromY != null) {
            getLocationOnScreen(at)
            val cy = currentCy() - at[1]
            val halfH = window(state, current()).second / 2f
            val top = (cy - halfH).roundToInt().coerceIn(0, height)
            val bottom = (cy + halfH).roundToInt().coerceIn(0, height)
            if (bottom > top) listOf(Rect(0, top, width, bottom)) else emptyList()
        } else {
            listOf(Rect(0, 0, width, height))
        }
        if (systemGestureExclusionRects != next) systemGestureExclusionRects = next
    }

    private var slideFromY: Float? = null
    private var slideProgress = 1f

    private fun currentCy(): Float {
        val shape = current()
        val targetCy = host.centre(half(shape))
        val slideStart = slideFromY
        return if (slideStart != null) {
            val u = 1f - slideProgress
            val eased = 1f - u * u * u
            slideStart + (targetCy - slideStart) * eased
        } else targetCy
    }

    private fun placeSlide(startY: Float, w: Float, h: Float) {
        val newCentre = host.centre(half(target(state)))
        val spanHalf = h / 2f
        val top = minOf(startY, newCentre) - spanHalf
        val bottom = maxOf(startY, newCentre) + spanHalf
        val mid = (top + bottom) / 2f
        host.window(w.roundToInt(), (bottom - top).roundToInt(), mid, state != State.Ghost)
    }

    /** The place moved, the shape did not. */
    fun reposition() {
        if (!isAttachedToWindow) return
        val goal = window(state, target(state))
        place(maxOf(goal.first, if (moving) width.toFloat() else 0f), maxOf(goal.second, if (moving) height.toFloat() else 0f))
        invalidate()
    }

    /** Glides vertically from [oldCentre] to the new target inside one window resize instead of updating WindowManager every frame. */
    fun slideFrom(oldCentre: Float) {
        if (!isAttachedToWindow) return
        val next = wanted
        val goal = target(next)
        val newCentre = host.centre(half(goal))
        if (next == State.Ghost || next == State.Note || next == State.Drop || next == State.Peek || next == State.Held ||
            host.reduced || abs(newCentre - oldCentre) < 1f) {
            slideFromY = null
            slideProgress = 1f
            settle()
            return
        }
        val fromSpan = window(state, current())
        val current = slideFromY?.let { it + (newCentre - it) * slideProgress } ?: oldCentre
        slideFromY = current
        slideProgress = 0f
        settle(placeWindow = false)
        val goalSpan = window(state, goal)
        val spanW = maxOf(fromSpan.first, goalSpan.first)
        val spanH = maxOf(fromSpan.second, goalSpan.second)
        placeSlide(current, spanW, spanH)
        frame()
    }

    /** Grows the window first, then lets the springs bring the shape there; it gets small once they rest. */
    fun settle() = settle(placeWindow = true)

    private fun settle(placeWindow: Boolean) {
        if (!isAttachedToWindow) return
        val next = wanted
        val to = target(next)
        val opening = to.depth * to.length >= depth.value * length.value
        state = next
        depth.to(to.depth, opening)
        length.to(to.length, opening)
        radius.to(to.r, opening)
        shoulder.to(to.s, opening)
        if (host.reduced || !started) springs.forEach { it.jump() }
        started = true
        alpha = if (next == State.Typing) 0.45f else 1f
        if (host.reduced || next == State.Ghost || next == State.Note || next == State.Drop || next == State.Peek || next == State.Held) {
            slideFromY = null
            slideProgress = 1f
        }
        exclude()
        if (placeWindow) {
            val goal = window(next, to)
            val from = window(next, current())
            val w = maxOf(goal.first, if (moving) width.toFloat() else from.first)
            val h = maxOf(goal.second, if (moving) height.toFloat() else from.second)
            val slideStart = slideFromY
            if (slideStart == null) {
                place(w, h)
            } else {
                placeSlide(slideStart, maxOf(goal.first, from.first), maxOf(goal.second, from.second))
            }
        }
        frame()
    }

    private val moving get() = springs.any { !it.atRest } || leaveFrom != 0L || slideFromY != null

    private fun place(w: Float, h: Float) =
        host.window(w.roundToInt(), h.roundToInt(), host.centre(half(target(state))), state != State.Ghost)

    private fun frame() {
        invalidate()
        if (posted) return
        posted = true
        last = 0
        Choreographer.getInstance().postFrameCallback(tick)
    }

    private val tick: Choreographer.FrameCallback = Choreographer.FrameCallback { time ->
        posted = false
        val framePeriod = 1f / (display?.refreshRate?.coerceAtLeast(60f) ?: 60f)
        val dt = if (last == 0L) framePeriod else ((time - last) / 1e9f).coerceAtMost(0.05f)
        last = time
        springs.forEach { it.step(dt) }
        val t = now()
        var more = springs.any { !it.atRest }
        if (slideFromY != null) {
            slideProgress = minOf(1f, slideProgress + dt / 0.22f)
            if (slideProgress >= 1f) slideFromY = null else more = true
            exclude()
        }
        val goal = if (face.note != null && !dragging && !holding) 1f else 0f
        if (fade != goal && (goal == 0f || t >= fadeFrom)) {
            fade = if (goal > fade) minOf(1f, fade + dt / 0.14f) else maxOf(0f, fade - dt / 0.08f)
        }
        if (fade != goal) more = true
        if (leaveFrom != 0L) {
            if (t - leaveFrom >= 260) {
                leaveFrom = 0
                dragging = false
                over = false
                settle()
                // The edge takes it in: a small bump.
                depth.push(4f)
            }
            more = true
        }
        if (lightFrom != 0L) {
            if (t - lightFrom >= 400) lightFrom = 0 else more = true
        }
        invalidate()
        if (more) {
            posted = true
            Choreographer.getInstance().postFrameCallback(tick)
        } else {
            last = 0
            place(window(state, target(state)).first, window(state, target(state)).second)
        }
    }

    /** Something copied here went to the laptop. */
    fun flash() {
        if (host.reduced) return
        lightFrom = now()
        frame()
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        stir()
        settle()
    }

    override fun onDetachedFromWindow() {
        super.onDetachedFromWindow()
        Choreographer.getInstance().removeFrameCallback(tick)
        posted = false
        started = false
        holding = false
        dragging = false
        over = false
        leaveFrom = 0
        slideFromY = null
        slideProgress = 1f
        cachedNote = null
        cachedLaid = null
        cachedBitmap = null
        cachedShader = null
        cachedWords = null
        removeCallbacks(hold)
        removeCallbacks(expand)
        removeCallbacks(idle)
    }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        super.onLayout(changed, l, t, r, b)
        exclude()
    }

    // Drawing

    override fun onDraw(canvas: Canvas) {
        if (hidden || host.away || state == State.Ghost && !moving) return
        getLocationOnScreen(at)
        val shape = current()
        val cy = currentCy() - at[1]
        val right = host.right

        canvas.save()
        if (right) canvas.scale(-1f, 1f, width / 2f, 0f)
        path.notch(cy, dp(shape.depth), dp(shape.length), dp(shape.r), dp(shape.s), true)
        fill.color = Black.toArgb()
        canvas.drawPath(path, fill)
        inside.set(path)
        path.notch(cy, dp(shape.depth) - 0.5f, dp(shape.length) - 1f, dp(shape.r), dp(shape.s), false)
        stroke.color = if (state == State.Drop) Ink3.toArgb() else 0x21FFFFFF
        canvas.drawPath(path, stroke)
        if (state == State.Rest || state == State.Held || state == State.Tucked || state == State.Typing || state == State.Peek) {
            drawLine(canvas, cy, shape)
        }
        canvas.restore()

        // Content is drawn the right way round, in the box the black takes.
        val w = dp(shape.depth)
        box.set(if (right) width - w else 0f, cy - dp(shape.length) / 2, if (right) width.toFloat() else w, cy + dp(shape.length) / 2)
        canvas.save()
        if (right) {
            mirror.setScale(-1f, 1f, width / 2f, 0f)
            inside.transform(mirror)
        }
        canvas.clipPath(inside)
        if (state == State.Drop) drawDrop(canvas, right)
        else shown?.takeIf { fade > 0f }?.let { drawNote(canvas, it) }
        canvas.restore()
    }

    private fun drawLine(canvas: Canvas, cy: Float, shape: Shape) {
        val (w, h) = line(size)
        val x = dp(shape.depth) / 2
        val half = dp(h) / 2
        fun part(from: Float, to: Float, color: Int) {
            fill.color = color
            canvas.drawRoundRect(x - dp(w) / 2, from, x + dp(w) / 2, to, dp(w) / 2, dp(w) / 2, fill)
        }
        val progress = face.progress
        if (progress != null) {
            part(cy - half, cy + half, Ink3.toArgb())
            if (progress > 0f) part(cy - half, cy - half + 2 * half * progress.coerceAtMost(1f), Ink.toArgb())
        } else {
            // Only the living connection dims: a failure and what moves stay bright.
            val live = if (dim && state == State.Rest) Live.copy(alpha = 0.45f) else Live
            part(cy - half, cy + half, when (face.light) { Light.Live -> live; Light.Fail -> Fail; Light.Off -> Ink3 }.toArgb())
        }
        if (lightFrom != 0L) {
            val t = (now() - lightFrom) / 400f
            val from = cy - half - half + t * 3 * half
            canvas.save()
            canvas.clipRect(x - dp(w), cy - half, x + dp(w), cy + half)
            part(from, from + half, Ink.toArgb())
            canvas.restore()
        }
    }

    private fun icon(res: Int, color: Int, cx: Float, cy: Float, side: Float, canvas: Canvas, alpha: Float) {
        val icon = icons.getOrPut(res) { context.getDrawable(res)!!.mutate() }
        icon.setTint(color)
        icon.alpha = (alpha * 255).roundToInt()
        icon.setBounds((cx - side / 2).roundToInt(), (cy - side / 2).roundToInt(), (cx + side / 2).roundToInt(), (cy + side / 2).roundToInt())
        icon.draw(canvas)
    }

    private class Words(val blocks: List<StaticLayout>, val width: Float, val height: Float)

    private fun words(alpha: Float = 1f): Words {
        val fs = resources.configuration.fontScale
        val base = cachedWords?.takeIf { cachedWordsAway == awayNow && cachedWordsFont == fs } ?: run {
            title.textSize = sp(14f)
            status.textSize = sp(12f)
            title.color = Ink.toArgb()
            status.color = Ink2.toArgb()
            val width = dp(120f - 16)
            val blocks = listOfNotNull(
                text("To laptop", title, width, 2, Layout.Alignment.ALIGN_CENTER),
                if (awayNow) text("Goes when the laptop is back", status, width, 4, Layout.Alignment.ALIGN_CENTER) else null,
            )
            // The laptop above them takes 38.
            Words(blocks, width, dp(34f) + blocks.sumOf { it.height + dp(4f).toDouble() }.toFloat()).also {
                cachedWords = it
                cachedWordsAway = awayNow
                cachedWordsFont = fs
            }
        }
        base.blocks.forEachIndexed { i, block -> block.paint.color = fade((if (i == 0) Ink else Ink2).toArgb(), alpha) }
        return base
    }

    // Longer than usual only when large letters need it.
    private fun dropLength() = maxOf(160f, words().height / resources.displayMetrics.density + 32)

    private fun drawDrop(canvas: Canvas, right: Boolean) {
        var alpha = 1f
        var shift = 0f
        var scale = 1f
        if (leaveFrom != 0L) {
            // Out through the edge: 260 ms, ease-in, down to 72%.
            val t = ((now() - leaveFrom) / 260f).coerceIn(0f, 1f)
            val eased = t * t
            if (host.reduced) alpha = 1 - t else {
                shift = (if (right) 1 else -1) * eased * box.width()
                scale = 1 - 0.28f * eased
            }
        }
        val words = words(alpha)
        canvas.save()
        canvas.translate(shift, 0f)
        canvas.scale(scale, scale, box.centerX(), box.centerY())
        var y = box.centerY() - words.height / 2
        icon(R.drawable.ic_laptop, Ink.toArgb(), box.centerX(), y + dp(14f), dp(28f), canvas, alpha)
        y += dp(38f)
        for (block in words.blocks) {
            canvas.save()
            canvas.translate(box.centerX() - words.width / 2, y)
            block.draw(canvas)
            canvas.restore()
            y += block.height + dp(4f)
        }
        canvas.restore()
    }

    var awayNow = false

    private fun fade(color: Int, alpha: Float) = (color and 0xFFFFFF) or ((android.graphics.Color.alpha(color) * alpha).roundToInt() shl 24)

    private fun text(text: String, paint: TextPaint, width: Float, lines: Int, align: Layout.Alignment = Layout.Alignment.ALIGN_NORMAL) =
        StaticLayout.Builder.obtain(text, 0, text.length, paint, width.roundToInt().coerceAtLeast(1))
            .setMaxLines(lines)
            .setEllipsize(TextUtils.TruncateAt.END)
            .setAlignment(align)
            .setIncludePad(false)
            .build()

    private class Laid(val title: StaticLayout, val status: StaticLayout, val textWidth: Float, val button: Float, val shape: Shape)

    private fun lay(note: Note): Laid {
        title.textSize = sp(14f)
        status.textSize = sp(12f)
        val pressed = note.button?.let { title.measureText(it) + dp(28f) } ?: 0f
        // 248 wide at most: what is left of it after the lead, the end and the button is for words.
        val room = dp(248f - 14) - lead(note) - (if (pressed > 0) pressed + dp(8f) else 0f)
        val lines = if (note.button != null) 6 else if (title.measureText(note.title) > room && note.status.isEmpty()) 3 else 1
        val natural = maxOf(
            title.measureText(note.title),
            status.measureText(note.status) + if (note.failed) dp(16f) else 0f,
        )
        val width = minOf(room, natural + 2)
        val name = text(if (lines == 1) TextUtils.ellipsize(note.title, title, width, TextUtils.TruncateAt.MIDDLE).toString() else note.title, title, width, lines)
        val under = text(note.status, status, width - if (note.failed) dp(16f) else 0f, 2)
        val textHeight = name.height + if (note.status.isEmpty()) 0f else under.height + dp(2f)
        val long = maxOf(56f, textHeight / resources.displayMetrics.density + 16)
        val deep = (lead(note) + dp(14f) + width + if (pressed > 0) pressed + dp(8f) else 0f) / resources.displayMetrics.density
        return Laid(name, under, width, pressed, Shape(minOf(248f, deep), long, 22f, 8f))
    }

    // A button takes the place of the picture, so that the words stay on two lines.
    private fun lead(note: Note) = dp(if (note.button == null) 8f + 40 + 10 else 16f)

    private fun noteShape() = face.note?.let { laid(it).shape } ?: rest(size)

    private fun laid(note: Note): Laid {
        val fs = resources.configuration.fontScale
        if (cachedNote === note && cachedFontScale == fs) cachedLaid?.let { return it }
        return lay(note).also {
            cachedNote = note
            cachedFontScale = fs
            cachedLaid = it
        }
    }

    private fun drawNote(canvas: Canvas, note: Note) {
        val laid = laid(note)
        // Where it ends up, so nothing in it moves while the black grows.
        val w = dp(laid.shape.depth)
        val left = if (host.right) width - w else 0f
        val rise = if (host.reduced) 0f else dp(6f) * (1 - fade)
        val cy = box.centerY() + rise
        val needsLayer = fade < 0.999f
        val layer = if (needsLayer) canvas.saveLayerAlpha(0f, 0f, width.toFloat(), height.toFloat(), (fade * 255).roundToInt()) else 0
        if (note.button == null) {
            val x = left + dp(8f)
            val picture = note.picture
            well.set(x, cy - dp(20f), x + dp(40f), cy + dp(20f))
            fill.color = Fill1.toArgb()
            if (picture != null) {
                val scale = maxOf(well.width() / picture.width, well.height() / picture.height)
                val shader = cachedShader?.takeIf { cachedBitmap === picture }
                    ?: BitmapShader(picture, android.graphics.Shader.TileMode.CLAMP, android.graphics.Shader.TileMode.CLAMP).also {
                        cachedBitmap = picture
                        cachedShader = it
                    }
                shaderMatrix.setScale(scale, scale)
                shaderMatrix.postTranslate(well.centerX() - picture.width * scale / 2, well.centerY() - picture.height * scale / 2)
                shader.setLocalMatrix(shaderMatrix)
                fill.shader = shader
                fill.color = Black.toArgb()
            }
            canvas.drawRoundRect(well, dp(9f), dp(9f), fill)
            fill.shader = null
            if (picture == null) icon(note.icon, Ink.toArgb(), well.centerX(), well.centerY(), dp(20f), canvas, 1f)
        }
        val tx = left + lead(note)
        val total = laid.title.height + if (note.status.isEmpty()) 0f else laid.status.height + dp(2f)
        var y = cy - total / 2
        title.color = Ink.toArgb()
        canvas.save()
        canvas.translate(tx, y)
        laid.title.draw(canvas)
        canvas.restore()
        if (note.status.isNotEmpty()) {
            y += laid.title.height + dp(2f)
            var sx = tx
            status.color = (if (note.failed) Fail else Ink2).toArgb()
            if (note.failed) {
                icon(R.drawable.ic_triangle_alert, Fail.toArgb(), sx + dp(6f), y + laid.status.getLineBottom(0) / 2f, dp(12f), canvas, 1f)
                sx += dp(16f)
            }
            canvas.save()
            canvas.translate(sx, y)
            laid.status.draw(canvas)
            canvas.restore()
        }
        button.setEmpty()
        note.button?.let {
            val bx = tx + laid.textWidth + dp(8f)
            button.set(bx, cy - dp(18f), bx + laid.button, cy + dp(18f))
            fill.color = Fill2.toArgb()
            canvas.drawRoundRect(button, dp(18f), dp(18f), fill)
            title.color = Ink.toArgb()
            canvas.drawText(it, button.centerX() - title.measureText(it) / 2, button.centerY() - (title.ascent() + title.descent()) / 2, title)
        }
        if (needsLayer) canvas.restoreToCount(layer)
    }

    // The finger

    private enum class Gesture { None, Pull, Move, Dismiss, Over }

    private var gesture = Gesture.None
    private var downX = 0f
    private var downY = 0f
    private var downAt = 0L

    // From the finger to the phone's edge, where an outward flick has to end.
    private var room = 0f

    // Where the bar was taken, so that it does not jump to the finger.
    private var grab = 0f
    private var byHold = false
    private var holding = false
    private var pullTucked = false
    private var tracker: VelocityTracker? = null
    private val slop = ViewConfiguration.get(context).scaledTouchSlop

    private val hold = Runnable {
        val note = face.note
        if (note != null && host.dragNote(this)) {
            gesture = Gesture.Over
            return@Runnable
        }
        byHold = true
        lift()
    }

    private fun lift() {
        removeCallbacks(hold)
        gesture = Gesture.Move
        lastTap = 0
        holding = true
        performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        settle()
    }

    private fun inward(x: Float) = if (host.right) downX - x else x - downX

    /** In screen terms: the window may change while the finger is down. */
    private fun track(event: MotionEvent) {
        val there = MotionEvent.obtain(event)
        there.setLocation(event.rawX, event.rawY)
        tracker?.addMovement(there)
        there.recycle()
    }

    /** Towards the middle of the screen, in dp a second. */
    private fun speed(): Float {
        val t = tracker ?: return 0f
        t.computeCurrentVelocity(1000)
        return (if (host.right) -t.xVelocity else t.xVelocity) / resources.displayMetrics.density
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        val x = event.rawX
        val y = event.rawY
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                stir()
                downX = x
                downY = y
                downAt = event.eventTime
                room = (if (host.right) width - 1f - event.x else event.x).coerceAtLeast(0f)
                grab = y - host.centre(half(current()))
                gesture = Gesture.None
                byHold = false
                holding = false
                tracker?.recycle()
                tracker = VelocityTracker.obtain()
                track(event)
                postDelayed(hold, HOLD)
            }
            MotionEvent.ACTION_MOVE -> {
                track(event)
                val dx = inward(x)
                val dy = abs(y - downY)
                if (gesture == Gesture.None) {
                    val note = face.note
                    when {
                        // Back, whatever becomes of it: nothing here answers to the rest of this touch.
                        !swipes && dx > slop && dx > dy -> {
                            removeCallbacks(hold)
                            gesture = Gesture.Over
                        }
                        // Steep: a thumb's arc is no slide along the edge.
                        note == null && dy >= dp(20f) && dy > 2f * abs(dx) -> lift()
                        swipes && note == null && dx >= dp(10f) && dx > 1.25f * dy -> {
                            removeCallbacks(hold)
                            gesture = Gesture.Pull
                            pullTucked = host.tucked
                            if (!pullTucked) host.prepare()
                        }
                        // The ringing stays until it is stopped.
                        note != null && note.button == null && -dx > slop && -dx > dy -> {
                            removeCallbacks(hold)
                            gesture = Gesture.Dismiss
                        }
                        abs(dx) > 2 * slop || dy > 2 * slop -> removeCallbacks(hold)
                    }
                }
                if (gesture == Gesture.Move) host.held(y - grab, x)
                if (gesture == Gesture.Pull && !pullTucked) host.pull((dx / dp(150f)).coerceIn(0f, 1f))
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                removeCallbacks(hold)
                val up = event.actionMasked == MotionEvent.ACTION_UP
                // A cancel would empty the tracker, and with it the speed.
                if (up) track(event) else lastTap = 0
                val dx = inward(x)
                val dy = abs(y - downY)
                // Android's Back takes any sideways touch at the edge, before a full slop: outward it is still ours.
                val out = minOf(if (up) slop.toFloat() else slop / 2f, maxOf(dp(2f), room * 0.5f))
                fun flung(least: Float) = -dx > out && speed() <= -least
                when (gesture) {
                    Gesture.Move -> {
                        holding = false
                        // A quick swipe up or down was meant for something else.
                        if (up && (byHold || event.eventTime - downAt >= SLIDE)) host.placed() else host.revert()
                        settle()
                    }
                    Gesture.Pull -> {
                        val far = dx >= dp(48f) || dx >= dp(18f) && speed() >= 250f
                        if (pullTucked) {
                            if (up && far) { host.wake(); host.open() }
                        } else host.letGo(up && far)
                    }
                    Gesture.Dismiss -> if (up && -dx >= dp(40f) || flung(400f)) host.dismissNote()
                    Gesture.None -> {
                        val note = face.note
                        if (note == null && !host.tucked && -dx > dy && flung(300f)) host.snooze()
                        // Too near the edge, or taken too early, to have become a Dismiss.
                        else if (note != null && note.button == null && -dx > dy && flung(400f)) host.dismissNote()
                        else if (up && abs(x - downX) <= slop && dy <= slop) tap(event)
                    }
                    Gesture.Over -> Unit
                }
                gesture = Gesture.None
                tracker?.recycle()
                tracker = null
            }
        }
        return true
    }

    private fun tap(event: MotionEvent) {
        val note = face.note
        if (note != null) {
            if (now() - noteAt < NEW_NOTE) return
            if (note.button != null && button.contains(event.x, event.y)) host.pressButton() else performClick()
            return
        }
        performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
        if ((!host.tucked && !host.doubleTapOpen) || (lastTap != 0L && event.downTime - lastTap <= DOUBLE_TAP)) {
            lastTap = 0
            if (host.tucked) host.wake() else performClick()
        } else {
            lastTap = event.eventTime
            // It felt that: once more.
            depth.push(if (host.tucked) 4f else 5f)
            frame()
        }
    }

    // Drop

    private var dragging = false
    private var over = false
    private var received: Any? = null

    override fun onDragEvent(event: DragEvent): Boolean {
        when (event.action) {
            DragEvent.ACTION_DRAG_STARTED -> {
                // One of Trey's own drags is followed to its end, without growing.
                if (!host.dragStarted(event)) return true
                removeCallbacks(hold)
                gesture = Gesture.Over
                lastTap = 0
                holding = false
                dragging = true
                over = false
                leaveFrom = 0
                settle()
            }
            // It grows only for a finger that stays, not for one passing by.
            DragEvent.ACTION_DRAG_ENTERED -> if (dragging) postDelayed(expand, HOVER)
            DragEvent.ACTION_DRAG_EXITED -> if (dragging) {
                removeCallbacks(expand)
                over = false
                settle()
            }
            DragEvent.ACTION_DROP -> {
                if (!dragging) return false
                removeCallbacks(expand)
                var clip = event.clipData
                var keep: Any? = null
                var taken = true
                if (Build.VERSION.SDK_INT >= 31 && clip != null) {
                    // Hands the content to the listener above, with the permission to read it.
                    taken = super.onDragEvent(event)
                    (received as ContentInfo?)?.let {
                        clip = it.clip
                        keep = it
                    }
                    received = null
                }
                clip?.let { host.drop(it, keep) }
                leave()
                return taken
            }
            DragEvent.ACTION_DRAG_ENDED -> {
                removeCallbacks(expand)
                if (dragging && leaveFrom == 0L) {
                    dragging = false
                    over = false
                    settle()
                }
                host.dragEnded()
            }
        }
        if (Build.VERSION.SDK_INT >= 31) super.onDragEvent(event)
        return true
    }

    private val expand = Runnable {
        if (!dragging) return@Runnable
        over = true
        performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
        settle()
    }

    private fun leave() {
        leaveFrom = now()
        frame()
    }
}
