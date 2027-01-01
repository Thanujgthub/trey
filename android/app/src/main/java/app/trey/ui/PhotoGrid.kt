package app.trey.ui

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import app.trey.BarItem
import app.trey.ItemState
import app.trey.R
import app.trey.Shot

/** A composed tile: where it is and the size its picture was loaded at. */
class Placed(var at: LayoutCoordinates, var px: Int)

/** [tiles] holds the composed tiles, so a picture can lift off from its real place. */
@Composable
fun PhotoGrid(
    shots: List<Shot>,
    sent: Map<android.net.Uri?, BarItem>,
    selected: Set<Long>,
    tiles: MutableMap<Long, Placed>,
    padding: PaddingValues,
    tap: (Shot) -> Unit,
    hold: (Shot) -> Unit,
    loadMore: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val grid = rememberLazyGridState()
    val nearEnd by remember(shots.size) {
        derivedStateOf { (grid.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0) >= shots.size - 45 }
    }
    LaunchedEffect(nearEnd, shots.size) { if (nearEnd) loadMore() }
    // New photos come in front; stay at the top if that is where the owner was.
    val newest = shots.firstOrNull()?.id
    LaunchedEffect(newest) {
        if (grid.firstVisibleItemIndex <= 5 && grid.firstVisibleItemScrollOffset == 0) grid.scrollToItem(0)
    }

    BoxWithConstraints(modifier) {
        val columns = if (maxWidth >= 600.dp) 5 else 3
        val px = with(LocalDensity.current) { ((maxWidth - 3.dp * (columns - 1)) / columns).roundToPx() }
        val selecting = selected.isNotEmpty()
        LazyVerticalGrid(
            GridCells.Fixed(columns),
            state = grid,
            contentPadding = padding,
            horizontalArrangement = Arrangement.spacedBy(3.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp),
        ) {
            items(shots, key = { it.id }, contentType = { "shot" }) { shot ->
                Tile(shot, px, sent[shot.uri], selecting, shot.id in selected, tiles, tap, hold)
            }
        }
    }
}

private val TileRounded = RoundedCornerShape(12.dp)

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Tile(
    shot: Shot,
    px: Int,
    item: BarItem?,
    selecting: Boolean,
    picked: Boolean,
    tiles: MutableMap<Long, Placed>,
    tap: (Shot) -> Unit,
    hold: (Shot) -> Unit,
) {
    val pickProgress by animateFloatAsState(if (picked) 1f else 0f, openSpring(0.001f), label = "pick")
    DisposableEffect(shot.id) { onDispose { tiles.remove(shot.id) } }
    val label = remember(shot) {
        if (shot.isVideo) "Video, ${day(shot.taken, "d MMMM")}, ${length(shot.lengthMs)}"
        else "Photo, ${day(shot.taken, "d MMMM")}"
    }

    Box(
        Modifier
            .aspectRatio(1f)
            .onPlaced { coords ->
                val existing = tiles[shot.id]
                if (existing != null) {
                    existing.at = coords
                    existing.px = px
                } else {
                    tiles[shot.id] = Placed(coords, px)
                }
            }
            .background(Fill1)
            .combinedClickable(
                onClickLabel = if (selecting) "Select" else "Send to laptop",
                onLongClickLabel = "Select",
                role = if (selecting) Role.Checkbox else Role.Button,
                onLongClick = { hold(shot) },
                onClick = { tap(shot) },
            )
            .semantics {
                contentDescription = label
                if (selecting) selected = picked
                else item?.let { stateDescription = it.status(true, System.currentTimeMillis()) }
            },
    ) {
        Thumb(
            shot.uri, px,
            Modifier.matchParentSize().graphicsLayer {
                val p = pickProgress
                val s = 1f - 0.12f * p
                scaleX = s
                scaleY = s
                shape = if (p > 0.01f) TileRounded else RectangleShape
                clip = p > 0.01f
            },
        )
        val badge = !selecting && item != null
        if (shot.isVideo) {
            Text(
                length(shot.lengthMs),
                Modifier
                    .align(if (badge) Alignment.BottomStart else Alignment.BottomEnd)
                    .padding(6.dp)
                    .background(Color(0x99000000), RoundedCornerShape(8.dp))
                    .padding(horizontal = 6.dp, vertical = 2.dp)
                    .clearAndSetSemantics {},
                style = MaterialTheme.typography.labelSmall.copy(fontFeatureSettings = "tnum"),
            )
        }
        if (selecting) SelectMark(picked)
        else if (item != null) Badge(item)
    }
}

@Composable
private fun BoxScope.SelectMark(picked: Boolean) = Box(
    Modifier
        .align(Alignment.TopStart)
        .padding(8.dp)
        .size(22.dp)
        .background(if (picked) Ink else Color(0x66000000), CircleShape)
        .then(if (picked) Modifier else Modifier.border(1.5.dp, Ink, CircleShape)),
    contentAlignment = Alignment.Center,
) {
    if (picked) Icon(painterResource(R.drawable.ic_check), null, Modifier.size(16.dp), tint = Black)
}

@Composable
internal fun BoxScope.Badge(item: BarItem) {
    val done = item.state == ItemState.Done
    Box(
        Modifier
            .align(Alignment.BottomEnd)
            .padding(8.dp)
            .size(24.dp)
            .background(if (done) Ink else Color(0xB3000000), CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        when (item.state) {
            ItemState.Done -> Icon(painterResource(R.drawable.ic_check), null, Modifier.size(16.dp), tint = Black)
            ItemState.Failed -> Icon(painterResource(R.drawable.ic_triangle_alert), null, Modifier.size(14.dp), tint = Fail)
            ItemState.Waiting -> Icon(painterResource(R.drawable.ic_arrow_up), null, Modifier.size(14.dp))
            ItemState.Moving -> CircularProgressIndicator(
                progress = { item.fraction() },
                modifier = Modifier.size(16.dp),
                color = Ink,
                strokeWidth = 2.dp,
                trackColor = Fill2,
                gapSize = 0.dp,
            )
        }
    }
}
