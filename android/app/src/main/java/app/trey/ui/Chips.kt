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

/** One thing on the bar, or files that moved together. [arrives] is true once for a thing that came from the laptop while the screen was up. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun Chip(
    set: List<BarItem>,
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
    // The first one stays the picture of its batch while the others follow.
    val item = set.last()
    // A file still coming from the laptop is not whole yet.
    val whole = set.filter { it.direction == Direction.ToLaptop || it.state == ItemState.Done }
    val px = with(LocalDensity.current) { 40.dp.roundToPx() }

    Box(modifier.graphicsLayer { translationY = drop.value * size.height }) {
        Row(
            Modifier
                .clip(RoundedCornerShape(18.dp))
                .background(Fill1)
                .combinedClickable(
                    role = Role.Button,
                    onClickLabel = if (whole.isEmpty()) "More" else if (item.kind == Kind.Text) "Copy" else "Open",
                    onLongClickLabel = "More",
                    onLongClick = { menu = true },
                    onClick = { if (whole.isEmpty()) menu = true else openItem(context, whole.last())?.let(say) },
                )
                .heightIn(min = 58.dp)
                .widthIn(max = 300.dp)
                .padding(start = 9.dp, end = 14.dp, top = 6.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            val picture = item.uri.takeIf { item in whole && (item.kind == Kind.Photo || item.kind == Kind.Video) }
            Thumb(picture, px, Modifier.size(40.dp).clip(RoundedCornerShape(9.dp))) {
                Icon(painterResource(item.kind.icon), null, Modifier.size(20.dp))
            }
            Column(Modifier.weight(1f, fill = false)) {
                Text(
                    set.title(),
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Status(set, connected, now)
                if (set.any { it.state == ItemState.Moving }) {
                    LinearProgressIndicator(
                        progress = { set.fraction() },
                        modifier = Modifier.padding(top = 3.dp).size(width = 120.dp, height = 2.dp),
                        color = Ink,
                        trackColor = Fill2,
                        gapSize = 0.dp,
                        drawStopIndicator = {},
                    )
                }
            }
        }
        ChipMenu(context, set, whole, menu, bar, say) { menu = false }
    }
}

@Composable
internal fun Status(set: List<BarItem>, connected: Boolean, now: Long) {
    val busy = set.any { it.state == ItemState.Moving || it.state == ItemState.Waiting }
    val failed = !busy && set.any { it.state == ItemState.Failed }
    val color = if (failed) Fail else Ink2
    val icon = when {
        busy -> null
        failed -> R.drawable.ic_triangle_alert
        set.first().direction == Direction.FromLaptop -> R.drawable.ic_arrow_down
        else -> R.drawable.ic_check
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        if (icon != null) Icon(painterResource(icon), null, Modifier.size(12.dp), tint = color)
        Text(
            set.status(connected, now),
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
    set: List<BarItem>,
    whole: List<BarItem>,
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
    val item = set.first()
    if (whole.isNotEmpty() && item.kind != Kind.Text) entry("Open", R.drawable.ic_external_link) { openItem(context, whole.last()) }
    // Android takes no more at once.
    if (whole.size in 1..500) entry("Share", R.drawable.ic_share_2) { share(context, whole) }
    if (item.text != null) entry("Copy", R.drawable.ic_copy) { copyItem(context, item) }
    val pinned = set.any { it.pinned }
    entry(if (pinned) "Unpin" else "Pin", if (pinned) R.drawable.ic_pin_off else R.drawable.ic_pin) {
        if (!pinned && things(bar.items.value).count { other -> other.any { it.pinned } } >= 4) "Only 4 can be pinned"
        else {
            bar.pin(item.thing, !pinned)
            null
        }
    }
    // Only the laptop can send its own files again.
    val failed = set.filter { it.state == ItemState.Failed && it.direction == Direction.ToLaptop && (it.uri != null || it.text != null) }
    if (failed.isNotEmpty()) entry("Try again", R.drawable.ic_rotate_cw) { failed.forEach { bar.retry(it.id) }; null }
    if (set.any { it.state == ItemState.Waiting || it.state == ItemState.Moving }) {
        entry("Cancel", R.drawable.ic_x) { bar.cancel(item.thing); null }
    }
    entry("Remove", R.drawable.ic_trash_2) { bar.remove(item.thing); null }
}
