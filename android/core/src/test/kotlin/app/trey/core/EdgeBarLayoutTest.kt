package app.trey.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class EdgeBarLayoutTest {
    @Test
    fun canShowEdgeBarOnPhonesAndTablets() {
        // Phone portrait: always allowed.
        assertTrue(EdgeBarLayout.canShowEdgeBar(1080, 2400, 3f))
        assertTrue(EdgeBarLayout.canShowEdgeBar(720, 1600, 2f))

        // Phone landscape (< 600 dp shortest side): disallowed.
        assertFalse(EdgeBarLayout.canShowEdgeBar(2400, 1080, 3f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(2400, 1198, 2f)) // 599 dp shortest side

        // Tablet / large screen landscape (>= 600 dp shortest side): allowed.
        assertTrue(EdgeBarLayout.canShowEdgeBar(1920, 1200, 2f)) // exact 600 dp shortest side
        assertTrue(EdgeBarLayout.canShowEdgeBar(2560, 1600, 2f)) // 800 dp shortest side
        assertTrue(EdgeBarLayout.canShowEdgeBar(1600, 2560, 2f)) // tablet portrait

        // Square screens: allowed only when >= 600 dp.
        assertTrue(EdgeBarLayout.canShowEdgeBar(1800, 1800, 2.5f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(1000, 1000, 2.5f))
    }

    @Test
    fun canShowEdgeBarGuardsInvalidDimensionsAndDensity() {
        assertFalse(EdgeBarLayout.canShowEdgeBar(0, 0, 2f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(0, 1000, 2f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(1000, 0, 2f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(2400, 1200, 0f))
        assertFalse(EdgeBarLayout.canShowEdgeBar(2400, 1200, -1f))
        // Portrait remains valid even if density is missing.
        assertTrue(EdgeBarLayout.canShowEdgeBar(1080, 2400, 0f))
    }

    @Test
    fun closedSideFlipThresholdsMatchPhonesAndCapOnTablets() {
        // 360 dp phone: proportional 40% (144 dp = 432 px) is below 160 dp cap (480 px).
        assertEquals(432f, EdgeBarLayout.closedSideFlipPx(1080, 3f), 0.01f)
        // 412 dp phone: capped at 160 dp (480 px vs 494.4 px).
        assertEquals(480f, EdgeBarLayout.closedSideFlipPx(1236, 3f), 0.01f)
        // 1280 dp tablet landscape: capped at 160 dp (320 px) rather than 40% (1024 px).
        assertEquals(320f, EdgeBarLayout.closedSideFlipPx(2560, 2f), 0.01f)
        assertEquals(0f, EdgeBarLayout.closedSideFlipPx(0, 2f), 0.01f)
    }

    @Test
    fun openSideFlipThresholdsMatchPhonesAndCapOnTablets() {
        // 360 dp phone: proportional 35% (126 dp = 378 px) is below 140 dp cap (420 px).
        assertEquals(378f, EdgeBarLayout.openSideFlipPx(1080, 3f), 0.01f)
        // 412 dp phone: capped at 140 dp (420 px vs 432.6 px).
        assertEquals(420f, EdgeBarLayout.openSideFlipPx(1236, 3f), 0.01f)
        // 1280 dp tablet landscape: capped at 140 dp (280 px) rather than 35% (896 px).
        assertEquals(280f, EdgeBarLayout.openSideFlipPx(2560, 2f), 0.01f)
        assertEquals(0f, EdgeBarLayout.openSideFlipPx(0, 2f), 0.01f)
    }
}
