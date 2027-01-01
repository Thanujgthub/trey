package app.trey.ui

import androidx.compose.animation.Crossfade
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.VisibilityThreshold
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import app.trey.BarItem
import app.trey.Direction
import app.trey.R
import app.trey.TreyBar
import kotlinx.coroutines.delay

/** The black bar: it merges with the top edge of the screen. */
@Composable
fun TopBar(
    bar: TreyBar,
    items: List<BarItem>,
    laptop: String,
    connected: Boolean,
    settings: () -> Unit,
    say: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val row = rememberLazyListState()
    val since = remember { System.currentTimeMillis() }
    val arrived = remember { HashSet<String>() }
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(items) {
        while (true) {
            now = System.currentTimeMillis()
            delay(20_000)
        }
    }
    // Not on every progress step: thousands of files may be on their way.
    val sets = remember(items) { things(items) }
    // A new chip goes in front; scroll after composition rather than during remember.
    val newest = sets.firstOrNull()?.first()?.thing
    LaunchedEffect(newest) {
        if (row.firstVisibleItemIndex == 0 && row.firstVisibleItemScrollOffset == 0) row.scrollToItem(0)
    }

    Column(
        modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(bottomStart = 32.dp, bottomEnd = 32.dp))
            .glassSurface()
            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
            .animateContentSize(openSpring(IntSize.VisibilityThreshold))
            .padding(bottom = 16.dp),
    ) {
        Row(
            Modifier.padding(start = 24.dp, end = 12.dp, top = 8.dp, bottom = 8.dp).heightIn(min = 48.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            // The logo is the connection light: its lower link is this phone.
            Crossfade(connected, label = "light") {
                Image(painterResource(if (it) R.drawable.ic_mark else R.drawable.ic_mark_off), null, Modifier.size(30.dp))
            }
            Text(
                if (connected) laptop else "Looking for $laptop",
                Modifier.weight(1f).padding(start = 12.dp, end = 8.dp).semantics {
                    heading()
                    if (connected) stateDescription = "Connected"
                },
                style = MaterialTheme.typography.titleLarge,
                // A name in one word shrinks rather than break in the middle.
                maxLines = if (connected && ' ' !in laptop) 1 else 2,
                autoSize = TextAutoSize.StepBased(
                    minFontSize = MaterialTheme.typography.titleSmall.fontSize,
                    maxFontSize = MaterialTheme.typography.titleLarge.fontSize,
                ),
                overflow = TextOverflow.Ellipsis,
            )
            IconButton(settings) {
                Icon(painterResource(R.drawable.ic_sliders_horizontal), "Settings", Modifier.size(22.dp))
            }
        }
        if (items.isEmpty()) {
            Box(
                Modifier.fillMaxWidth().heightIn(min = 58.dp).padding(horizontal = 24.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text("Tap a photo. It lands on your laptop.", style = MaterialTheme.typography.bodyMedium, color = Ink2)
            }
        } else {
            LazyRow(
                state = row,
                contentPadding = PaddingValues(horizontal = 16.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                items(sets, key = { it.first().thing }) { set ->
                    val item = set.first()
                    Chip(
                        set, connected, now, bar,
                        arrives = { item.direction == Direction.FromLaptop && item.at >= since && arrived.add(item.thing) },
                        say = say,
                        modifier = Modifier.animateItem(placementSpec = openSpring()),
                    )
                }
            }
        }
    }
}
