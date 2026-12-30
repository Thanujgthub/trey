package app.trey.side

import android.graphics.Path
import app.trey.SideSize
import kotlin.math.abs
import kotlin.math.sqrt

/** The black shape, in dp: how far it comes out, how long it is along the edge, corner and shoulder. */
data class Shape(val depth: Float, val length: Float, val r: Float, val s: Float) {
    fun towards(to: Shape, p: Float) = Shape(
        depth + (to.depth - depth) * p, length + (to.length - length) * p, r + (to.r - r) * p, s + (to.s - s) * p,
    )
}

/** Rest shape and the length and width of the line in it. */
fun rest(size: SideSize) = when (size) {
    SideSize.Small -> Shape(5f, 60f, 4f, 3f)
    SideSize.Medium -> Shape(7f, 80f, 6f, 4f)
    SideSize.Large -> Shape(12f, 104f, 9f, 6f)
}

/** Snoozed by a flick: hardly there. */
val tucked = Shape(3f, 40f, 2f, 1f)

/** Out of sight until it is needed. */
val ghost = Shape(0f, 0f, 0f, 0f)

/** While the keyboard is open. */
val typing = Shape(3f, 48f, 2f, 2f)

/** Something is dragged somewhere: the bar shows it takes it, and stays out of the way. */
val peek = Shape(10f, 92f, 8f, 5f)

fun line(size: SideSize) = when (size) {
    SideSize.Small -> 2f to 22f
    SideSize.Medium -> 2f to 28f
    SideSize.Large -> 3f to 40f
}

/**
 * The laptop's bar turned by a quarter: it hangs from the left edge, its middle at [cy]. The right side is the
 * mirror of it. Not [closed] leaves out the screen's edge, for the hairline. All in pixels.
 */
fun Path.notch(cy: Float, depth: Float, length: Float, radius: Float, shoulder: Float, closed: Boolean): Path {
    reset()
    if (depth < 0.5f || length < 1f) return this
    var r = radius
    var s = shoulder
    if (r + s > depth) {
        val f = depth / (r + s)
        r *= f
        s *= f
    }
    val top = cy - length / 2
    val bottom = cy + length / 2
    moveTo(0f, top - s)
    arcTo(0f, top - 2 * s, 2 * s, top, 180f, -90f, false)
    lineTo(depth - r, top)
    arcTo(depth - 2 * r, top, depth, top + 2 * r, 270f, 90f, false)
    lineTo(depth, bottom - r)
    arcTo(depth - 2 * r, bottom - 2 * r, depth, bottom, 0f, 90f, false)
    lineTo(s, bottom)
    arcTo(0f, bottom, 2 * s, bottom + 2 * s, 270f, -90f, false)
    if (closed) close()
    return this
}

/** A damped spring, as on the laptop (Motion.cs). Stiffness and damping ratio from DESIGN.md. */
class Spring(var value: Float) {
    var target = value
    private var velocity = 0f
    private var k = 341f
    private var c = 0f

    fun to(to: Float, opening: Boolean) {
        target = to
        k = if (opening) 341f else 584f
        c = 2 * (if (opening) 0.86f else 1f) * sqrt(k)
    }

    fun jump(to: Float = target) {
        target = to
        value = to
        velocity = 0f
    }

    fun push(by: Float) {
        value += by
    }

    val atRest get() = abs(target - value) < 0.1f && abs(velocity) < 2f

    fun step(seconds: Float) {
        if (atRest) return jump()
        var left = seconds
        while (left > 0f) {
            val h = minOf(left, 0.002f)
            velocity += (k * (target - value) - c * velocity) * h
            value += velocity * h
            left -= h
        }
    }
}
