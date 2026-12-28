package app.trey.ui

import androidx.compose.animation.core.Animatable
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalAccessibilityManager
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay

private val shape = RoundedCornerShape(bottomStart = 24.dp, bottomEnd = 24.dp)

/** The share screen: a small black bar out of the top edge. It leaves by itself once [progress] is null. */
@Composable
fun EdgeBar(title: String, status: String, icon: Int, thumb: ImageBitmap?, progress: Float?, onGone: () -> Unit) {
    val reduced = reducedMotion()
    // 0 is above the edge, 1 is out.
    val out = remember { Animatable(0f) }
    val gone by rememberUpdatedState(onGone)
    val stay = LocalAccessibilityManager.current?.calculateRecommendedTimeoutMillis(1200, containsText = true) ?: 1200L
    LaunchedEffect(if (progress == null) status else null) {
        out.animateTo(1f, openSpring())
        if (progress == null) {
            delay(stay)
            out.animateTo(0f, closeSpring())
            gone()
        }
    }
    Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.TopCenter) {
        Column(
            Modifier
                .graphicsLayer {
                    if (reduced) alpha = out.value else translationY = (out.value - 1f) * size.height
                }
                .widthIn(max = 420.dp)
                .fillMaxWidth(0.92f)
                .clip(shape)
                .background(Black)
                // It floats over other apps: the hairline keeps it readable on a black one.
                .border(1.dp, Color(0x21FFFFFF), shape)
                .windowInsetsPadding(WindowInsets.statusBars)
                .padding(12.dp)
                .semantics(mergeDescendants = true) { if (progress == null) liveRegion = LiveRegionMode.Polite },
        ) {
            Row(
                Modifier.heightIn(min = 40.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                val well = Modifier.size(40.dp).clip(RoundedCornerShape(9.dp))
                if (thumb != null) Image(thumb, null, well, contentScale = ContentScale.Crop)
                else Box(well.background(Fill1), contentAlignment = Alignment.Center) {
                    Icon(painterResource(icon), null, Modifier.size(20.dp))
                }
                Column(Modifier.weight(1f)) {
                    Text(title, style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(status, style = MaterialTheme.typography.bodySmall.copy(fontFeatureSettings = "tnum"), color = Ink2)
                    if (progress != null) {
                        LinearProgressIndicator(
                            progress = { progress },
                            modifier = Modifier.fillMaxWidth().padding(top = 6.dp).heightIn(max = 2.dp),
                            color = Ink,
                            trackColor = Fill2,
                            gapSize = 0.dp,
                            drawStopIndicator = {},
                        )
                    }
                }
            }
        }
    }
}
