package app.trey.side

import android.content.Context
import android.content.Intent
import android.view.HapticFeedbackConstants
import android.view.View
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.BarItem
import app.trey.Copying
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.LinkState
import app.trey.MainActivity
import app.trey.PhotoAccess
import app.trey.R
import app.trey.Shot
import app.trey.TreyBar
import app.trey.ui.Badge
import app.trey.ui.Fill1
import app.trey.ui.Fill2
import app.trey.ui.Ink2
import app.trey.ui.Status
import app.trey.ui.Thumb
import app.trey.ui.Thumbs
import app.trey.ui.allowBackground
import app.trey.ui.day
import app.trey.ui.icon
import app.trey.ui.length
import app.trey.ui.openItem
import app.trey.ui.start
import app.trey.ui.status
import app.trey.ui.thing
import app.trey.ui.things
import app.trey.ui.title
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

private fun openApp(context: Context) = start(context, Intent(context, MainActivity::class.java))

/** The open bar, top to bottom. */
@Composable
fun PanelContent(
    bar: TreyBar,
    right: Boolean,
    close: () -> Unit,
    claim: () -> Unit,
    sent: () -> Unit,
    takeBump: () -> Unit,
    dragOut: () -> Unit,
) {
    val context = LocalContext.current
    val view = LocalView.current
    val link by bar.link.collectAsStateWithLifecycle()
    val laptop by bar.laptop.collectAsStateWithLifecycle()
    val items by bar.items.collectAsStateWithLifecycle()
    val health by bar.health.collectAsStateWithLifecycle()
    val prefs by bar.prefs.collectAsStateWithLifecycle()
    val connected = link == LinkState.Connected

    var line by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(line) {
        if (line != null) {
            delay(3000)
            line = null
        }
    }
    val say: (String) -> Unit = { line = it }

    Column {
        Header(laptop ?: "your laptop", connected, line) {
            openApp(context)
            close()
        }
        when {
            !health.mayRunInBackground -> Off("Trey may be stopped in the background") { allowBackground(context); close() }
            prefs.clipboardToLaptop && health.copying == Copying.Ask -> Off("Copying is off") { bar.askCopying(); close() }
        }
        Photos(bar, items, right, say, openApp = { openApp(context); close() }, claim, sent, takeBump) { shot, picture ->
            if (drag(view, clipOf(shot.name, listOf(shot.mime), listOf(shot.uri)), picture, shot.name)) dragOut()
        }
        Things(items, connected, open = { openItem(context, it)?.let(say) ?: close() }, Modifier.weight(1f, fill = false)) { set, picture ->
            val clip = clipOf(set)
            if (clip != null && drag(view, clip, picture, set.title())) dragOut()
        }
        Buttons(
            clipboard = {
                claim()
                // A line means nothing went: then it stays open to be read.
                bar.sendClipboard { if (it == null) sent() else say(it) }
            },
            files = {
                start(
                    context,
                    Intent().setClassName(context, "app.trey.Files").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK),
                )?.let(say) ?: close()
            },
        )
    }
}

@Composable
private fun Header(laptop: String, connected: Boolean, line: String?, open: () -> Unit) = Row(
    Modifier
        .fillMaxWidth()
        .clickable(onClickLabel = "Open Trey", onClick = open)
        .heightIn(min = 60.dp)
        .padding(horizontal = 16.dp, vertical = 8.dp),
    verticalAlignment = Alignment.CenterVertically,
) {
    Image(painterResource(if (connected) R.drawable.ic_mark else R.drawable.ic_mark_off), null, Modifier.size(24.dp))
    Column(Modifier.padding(start = 12.dp)) {
        Text(laptop, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(
            line ?: if (connected) "Connected" else "Looking for it",
            Modifier.semantics { if (line != null) liveRegion = LiveRegionMode.Polite },
            style = MaterialTheme.typography.bodySmall,
            color = Ink2,
            maxLines = 2,
        )
    }
}

@Composable
private fun Off(text: String, allow: () -> Unit) = Row(
    Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(start = 16.dp, end = 8.dp),
    verticalAlignment = Alignment.CenterVertically,
) {
    Text(text, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium)
    TextButton(allow, Modifier.heightIn(min = 48.dp)) { Text("Allow") }
}

@Composable
private fun Photos(
    bar: TreyBar,
    items: List<BarItem>,
    right: Boolean,
    say: (String) -> Unit,
    openApp: () -> Unit,
    claim: () -> Unit,
    sent: () -> Unit,
    takeBump: () -> Unit,
    drag: (Shot, android.graphics.Bitmap?) -> Unit,
) {
    val access by bar.photoAccess.collectAsStateWithLifecycle()
    if (access == PhotoAccess.None) return Off("Allow photos to see them here", openApp)
    val shots by bar.shots.collectAsStateWithLifecycle()
    if (shots.isEmpty()) return
    val gone = remember(items) {
        items.asReversed().filter { it.direction == Direction.ToLaptop && it.uri != null }.associateBy { it.uri }
    }
    val row = rememberLazyListState()
    val nearEnd by remember(shots.size) {
        derivedStateOf { (row.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0) >= shots.size - 10 }
    }
    LaunchedEffect(nearEnd, shots.size) { if (nearEnd) bar.loadMoreShots() }
    LazyRow(
        Modifier.padding(vertical = 4.dp),
        state = row,
        contentPadding = PaddingValues(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        items(shots, key = { it.id }) { shot ->
            Tile(shot, gone[shot.uri], right, drag) {
                takeBump()
                claim()
                bar.send(listOf(shot))
                sent()
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Tile(shot: Shot, item: BarItem?, right: Boolean, drag: (Shot, android.graphics.Bitmap?) -> Unit, send: () -> Unit) {
    val view = LocalView.current
    val scope = rememberCoroutineScope()
    val px = with(LocalDensity.current) { 84.dp.roundToPx() }
    val leave = remember { Animatable(0f) }
    val back = remember { Animatable(1f) }
    var x by remember { mutableStateOf(0f) }
    val label = remember(shot) {
        if (shot.isVideo) "Video, ${day(shot.taken, "d MMMM")}, ${length(shot.lengthMs)}"
        else "Photo, ${day(shot.taken, "d MMMM")}"
    }
    Box(
        Modifier
            .zIndex(if (leave.value > 0f) 1f else 0f)
            .onPlaced { x = it.positionInRoot().x }
            .graphicsLayer {
                val t = leave.value
                translationY = -10.dp.toPx() * minOf(1f, t * 4)
                translationX = (if (right) (WIDTH.dp.toPx() - x) else -(x + size.width)) * t
                scaleX = 1f - 0.28f * t
                scaleY = scaleX
                alpha = back.value
            }
            .size(84.dp)
            .clip(RoundedCornerShape(12.dp))
            .combinedClickable(
                onClickLabel = "Send to laptop",
                onLongClickLabel = "Drag",
                role = Role.Button,
                onLongClick = { drag(shot, Thumbs.cached(Thumbs.key(shot.uri, px))?.asAndroidBitmap()) },
                onClick = {
                    view.performHapticFeedback(if (android.os.Build.VERSION.SDK_INT >= 30) HapticFeedbackConstants.CONFIRM else HapticFeedbackConstants.VIRTUAL_KEY)
                    scope.launch {
                        try {
                            if (android.animation.ValueAnimator.areAnimatorsEnabled()) {
                                leave.animateTo(1f, tween(260, easing = FastOutLinearInEasing))
                            }
                        } finally {
                            // Also when the row was moved on and the tile is gone.
                            send()
                        }
                        back.snapTo(0f)
                        leave.snapTo(0f)
                        back.animateTo(1f, tween(140))
                    }
                },
            )
            .semantics {
                contentDescription = label
                item?.let { stateDescription = it.status(true, System.currentTimeMillis()) }
            },
    ) {
        Thumb(shot.uri, px, Modifier.matchParentSize())
        if (shot.isVideo) {
            Text(
                length(shot.lengthMs),
                Modifier
                    .align(if (item != null) Alignment.BottomStart else Alignment.BottomEnd)
                    .padding(6.dp)
                    .background(Color(0x99000000), RoundedCornerShape(8.dp))
                    .padding(horizontal = 6.dp, vertical = 2.dp)
                    .clearAndSetSemantics {},
                style = MaterialTheme.typography.labelSmall.copy(fontFeatureSettings = "tnum"),
            )
        }
        if (item != null) Badge(item)
    }
}

private const val WIDTH = 304

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Things(
    items: List<BarItem>,
    connected: Boolean,
    open: (BarItem) -> Unit,
    modifier: Modifier,
    drag: (List<BarItem>, android.graphics.Bitmap?) -> Unit,
) {
    val sets = remember(items) { things(items) }
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(items) {
        while (true) {
            now = System.currentTimeMillis()
            delay(20_000)
        }
    }
    if (sets.isEmpty()) {
        Box(Modifier.fillMaxWidth().heightIn(min = 72.dp).padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
            Text(
                "Drag anything here. It lands on your laptop.",
                style = MaterialTheme.typography.bodyMedium,
                color = Ink2,
                textAlign = TextAlign.Center,
            )
        }
        return
    }
    val list = rememberLazyListState()
    // The newest is on top each time it opens or something new comes.
    LaunchedEffect(sets.first().first().thing) { list.scrollToItem(0) }
    val px = with(LocalDensity.current) { 40.dp.roundToPx() }
    LazyColumn(modifier, list) {
        items(sets, key = { it.first().thing }) { set ->
            val item = set.last()
            // A file still coming from the laptop is not whole yet.
            val whole = set.filter { it.direction == Direction.ToLaptop || it.state == ItemState.Done }
            val picture = item.uri.takeIf { item in whole && (item.kind == Kind.Photo || item.kind == Kind.Video) }
            Row(
                Modifier
                    .animateItem()
                    .fillMaxWidth()
                    .combinedClickable(
                        role = Role.Button,
                        onClickLabel = if (item.kind == Kind.Text) "Copy" else "Open",
                        onLongClickLabel = "Drag",
                        onLongClick = {
                            if (whole.isNotEmpty()) drag(whole, picture?.let { Thumbs.cached(Thumbs.key(it, px)) }?.asAndroidBitmap())
                        },
                        onClick = { if (whole.isNotEmpty()) open(whole.last()) },
                    )
                    .heightIn(min = 56.dp)
                    .padding(horizontal = 16.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Thumb(picture, px, Modifier.size(40.dp).clip(RoundedCornerShape(9.dp))) {
                    Icon(painterResource(item.kind.icon), null, Modifier.size(20.dp))
                }
                Column(Modifier.weight(1f)) {
                    Text(set.title(), style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
                    Status(set, connected, now)
                }
            }
        }
    }
}

@Composable
private fun Buttons(clipboard: () -> Unit, files: () -> Unit) {
    val space = Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 8.dp, bottom = 16.dp)
    val clip: @Composable (Modifier) -> Unit = { PanelButton("Clipboard", R.drawable.ic_clipboard_paste, it, clipboard) }
    val file: @Composable (Modifier) -> Unit = { PanelButton("Files", R.drawable.ic_file, it, files) }
    // Side by side until large letters no longer fit half the width.
    if (LocalDensity.current.fontScale > 1.3f) {
        Column(space, verticalArrangement = Arrangement.spacedBy(8.dp)) {
            clip(Modifier.fillMaxWidth())
            file(Modifier.fillMaxWidth())
        }
    } else {
        Row(space, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            clip(Modifier.weight(1f))
            file(Modifier.weight(1f))
        }
    }
}

@Composable
private fun PanelButton(label: String, icon: Int, modifier: Modifier, click: () -> Unit) = FilledTonalButton(
    click, modifier.heightIn(min = 48.dp), shape = CircleShape, contentPadding = PaddingValues(horizontal = 8.dp),
) {
    Icon(painterResource(icon), null, Modifier.size(20.dp))
    Text(label, Modifier.padding(start = 8.dp), maxLines = 1)
}
