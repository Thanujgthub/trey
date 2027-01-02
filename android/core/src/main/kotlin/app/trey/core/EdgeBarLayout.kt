package app.trey.core

/**
 * Pure geometry helpers for edge bar availability and Left/Right drag thresholds across phones and tablets.
 */
object EdgeBarLayout {
    private const val MIN_TABLET_SHORTEST_SIDE_DP = 600f
    private const val CLOSED_FLIP_FRACTION = 0.40f
    private const val CLOSED_FLIP_MAX_DP = 160f
    private const val OPEN_FLIP_FRACTION = 0.35f
    private const val OPEN_FLIP_MAX_DP = 140f

    /**
     * Returns `true` when the edge bar may be shown: in portrait ([heightPx] > [widthPx]),
     * or in landscape/square when the shortest side is at least 600 dp.
     */
    fun canShowEdgeBar(widthPx: Int, heightPx: Int, density: Float): Boolean {
        if (widthPx <= 0 || heightPx <= 0) return false
        if (heightPx > widthPx) return true
        return density > 0f && minOf(widthPx, heightPx) / density >= MIN_TABLET_SHORTEST_SIDE_DP
    }

    /**
     * Horizontal drag threshold (in pixels) for flipping the closed edge handle between Left and Right.
     */
    fun closedSideFlipPx(widthPx: Int, density: Float): Float {
        if (widthPx <= 0) return 0f
        val proportional = widthPx * CLOSED_FLIP_FRACTION
        return if (density > 0f) minOf(proportional, CLOSED_FLIP_MAX_DP * density) else proportional
    }

    /**
     * Horizontal drag threshold (in pixels) for flipping the open panel header between Left and Right.
     */
    fun openSideFlipPx(widthPx: Int, density: Float): Float {
        if (widthPx <= 0) return 0f
        val proportional = widthPx * OPEN_FLIP_FRACTION
        return if (density > 0f) minOf(proportional, OPEN_FLIP_MAX_DP * density) else proportional
    }
}
