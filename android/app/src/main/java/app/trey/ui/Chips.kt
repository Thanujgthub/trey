package app.trey.ui

import android.content.Context
import androidx.compose.animation.core.Animatable
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import app.trey.BarItem
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.R
import app.trey.TreyBar

/** [arrives] is true once for a thing that came from the laptop while the screen was up. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun Chip(
    item: BarItem,
    connected: Boolean,
    now: Long,
    bar: TreyBar,
    arrives: () -> Boolean,
    say: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    val reduced = reducedMotion()
    var menu by remember { mutableStateOf(false) }
    val drop = remember { Animatable(if (!reduced && arrives()) -1.5f else 0f) }
    LaunchedEffect(Unit) { drop.animateTo(0f, openSpring()) }
    // A file still coming from the laptop is not whole yet.
    val whole = item.direction == Direction.ToLaptop || item.state == ItemState.Done
    val px = with(LocalDensity.current) { 40.dp.roundToPx() }

    Box(modifier.graphicsLayer { translationY = drop.value * size.height }) {
        Row(
            Modifier
                .clip(RoundedCornerShape(18.dp))
                .background(Fill1)
                .combinedClickable(
                    role = Role.Button,
                    onClickLabel = if (item.kind == Kind.Text) "Copy" else "Open",
                    onLongClickLabel = "More",
                    onLongClick = { menu = true },
                    onClick = { if (whole) openItem(context, item)?.let(say) },
                )
                .heightIn(min = 58.dp)
                .widthIn(max = 300.dp)
                .padding(start = 9.dp, end = 14.dp, top = 6.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            val picture = item.uri.takeIf { whole && (item.kind == Kind.Photo || item.kind == Kind.Video) }
            Thumb(picture, px, Modifier.size(40.dp).clip(RoundedCornerShape(9.dp))) {
                Icon(painterResource(item.kind.icon), null, Modifier.size(20.dp))
            }
            Column(Modifier.weight(1f, fill = false)) {
                Text(
                    item.name,
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Status(item, connected, now)
                if (item.state == ItemState.Moving) {
                    LinearProgressIndicator(
                        progress = { item.fraction() },
                        modifier = Modifier.padding(top = 3.dp).size(width = 120.dp, height = 2.dp),
                        color = Ink,
                        trackColor = Fill2,
                        gapSize = 0.dp,
                        drawStopIndicator = {},
                    )
                }
            }
        }
        ChipMenu(context, item, whole, menu, bar, say) { menu = false }
    }
}

@Composable
private fun Status(item: BarItem, connected: Boolean, now: Long) {
    val color = if (item.state == ItemState.Failed) Fail else Ink2
    val icon = when {
        item.state == ItemState.Failed -> R.drawable.ic_triangle_alert
        item.state != ItemState.Done -> null
        item.direction == Direction.FromLaptop -> R.drawable.ic_arrow_down
        else -> R.drawable.ic_check
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        if (icon != null) Icon(painterResource(icon), null, Modifier.size(12.dp), tint = color)
        Text(
            item.status(connected, now),
            style = MaterialTheme.typography.bodySmall.copy(fontFeatureSettings = "tnum"),
            color = color,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

@Composable
private fun ChipMenu(
    context: Context,
    item: BarItem,
    whole: Boolean,
    open: Boolean,
    bar: TreyBar,
    say: (String) -> Unit,
    close: () -> Unit,
) = DropdownMenu(open, close) {
    @Composable
    fun entry(label: String, icon: Int, act: () -> String?) = DropdownMenuItem(
        text = { Text(label) },
        leadingIcon = { Icon(painterResource(icon), null, Modifier.size(20.dp)) },
        onClick = {
            close()
            act()?.let(say)
        },
    )
    if (whole && item.kind != Kind.Text) entry("Open", R.drawable.ic_external_link) { openItem(context, item) }
    if (whole) entry("Share", R.drawable.ic_share_2) { shareItem(context, item) }
    if (item.text != null) entry("Copy", R.drawable.ic_copy) { copyItem(context, item) }
    if (item.state == ItemState.Failed) entry("Try again", R.drawable.ic_rotate_cw) { bar.retry(item.id); null }
    if (item.state == ItemState.Waiting || item.state == ItemState.Moving) {
        entry("Cancel", R.drawable.ic_x) { bar.cancel(item.id); null }
    }
    entry("Remove", R.drawable.ic_trash_2) { bar.remove(item.id); null }
}
