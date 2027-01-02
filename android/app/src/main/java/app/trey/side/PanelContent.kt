package app.trey.side

import android.content.Context
import android.content.Intent
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.ExperimentalComposeUiApi
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.RequestDisallowInterceptTouchEvent
import androidx.compose.ui.input.pointer.pointerInteropFilter
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.BarItem
import app.trey.ClipItem
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.LaptopInfo
import app.trey.LinkState
import app.trey.MainActivity
import app.trey.ShareActivity
import app.trey.PhotoAccess
import app.trey.R
import app.trey.Shot
import app.trey.TreyBar
import app.trey.core.isValidWebUrl
import app.trey.ui.Badge
import app.trey.ui.Fill1
import app.trey.ui.Fill2
import app.trey.ui.Ink2
import app.trey.ui.Status
import app.trey.ui.Thumb
import app.trey.ui.Thumbs
import app.trey.ui.allowBackground
import app.trey.ui.capture
import app.trey.ui.copyText
import app.trey.ui.day
import app.trey.ui.icon
import app.trey.ui.length
import app.trey.ui.openItem
import app.trey.ui.reducedMotion
import app.trey.ui.share
import app.trey.ui.start
import app.trey.ui.status
import app.trey.ui.thing
import app.trey.ui.things
import app.trey.ui.title
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

private fun openApp(context: Context) = start(context, Intent(context, MainActivity::class.java))

/** The open bar, top to bottom. [carry] takes the touches on the header, which move the whole panel. */
@Composable
fun PanelContent(
    bar: TreyBar,
    right: Boolean,
    close: () -> Unit,
    claim: () -> Unit,
    sent: () -> Unit,
    takeBump: () -> Unit,
    dragOut: () -> Unit,
    carry: (MotionEvent) -> Boolean,
) {
    val context = LocalContext.current
    val view = LocalView.current
    val link by bar.link.collectAsStateWithLifecycle()
    val laptop by bar.laptop.collectAsStateWithLifecycle()
    val items by bar.items.collectAsStateWithLifecycle()
    val health by bar.health.collectAsStateWithLifecycle()
    val info by bar.laptopInfo.collectAsStateWithLifecycle()
    val clips by bar.recentClips.collectAsStateWithLifecycle()
    var copies by remember { mutableStateOf(false) }
    val connected = link == LinkState.Connected

    var line by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(line) {
        if (line != null) {
            delay(3000)
            line = null
        }
    }
    val say: (String) -> Unit = { line = it }

    val sets = remember(items) { things(items) }
    val pinned = remember(sets) { sets.filter { set -> set.any { it.pinned } } }
    // The newest link copied or sent here.
    val url = remember(clips, sets, connected, info.features) {
        (clips.firstOrNull()?.takeIf { it.isLink && !it.fromLaptop }?.text
            ?: items.firstOrNull { it.kind == Kind.Link && it.direction == Direction.ToLaptop }?.text)
            ?.trim()?.takeIf { connected && "link-open" in info.features && isValidWebUrl(it) }
    }
    val dragSet: (List<BarItem>, android.graphics.Bitmap?) -> Unit = { set, picture ->
        val clip = clipOf(set)
        if (clip != null && drag(view, clip, picture, set.title())) dragOut()
    }
    val open: (BarItem) -> Unit = { openItem(context, it)?.let(say) ?: close() }

    val middleScroll = rememberScrollState()
    val newestThing = sets.firstOrNull()?.firstOrNull()?.thing
    LaunchedEffect(newestThing) {
        if (newestThing != null && !copies) middleScroll.scrollTo(0)
    }

    Column {
        val battery = info.battery?.takeIf { connected }
        Header(
            laptop ?: "your laptop",
            line ?: if (!connected) "Looking for it" else if (battery == null) "Connected" else "Connected · laptop $battery%",
            connected, line != null, carry,
        ) {
            openApp(context)
            close()
        }
        Column(Modifier.weight(1f, fill = false).verticalScroll(middleScroll)) {
            if (!health.mayRunInBackground) Off("Trey may be stopped in the background") { allowBackground(context); close() }
            if (pinned.isNotEmpty()) Pinned(pinned, open, dragSet)
            if (connected && info.canControl) LaptopStrip(info, bar::laptopCommand)
            Photos(bar, items, right, say, openApp = { openApp(context); close() }, claim, sent, takeBump) { shot, picture ->
                if (drag(view, clipOf(shot.name, listOf(shot.mime), listOf(shot.uri)), picture, shot.name)) dragOut()
            }
            val reduced = reducedMotion()
            AnimatedContent(
                copies,
                Modifier.fillMaxWidth(),
                transitionSpec = {
                    val enter = if (reduced) fadeIn(tween(120))
                    else fadeIn(tween(160, 15, FastOutSlowInEasing)) + slideInVertically(tween(160, 15, FastOutSlowInEasing)) { it / 16 }
                    enter togetherWith fadeOut(tween(90, easing = FastOutSlowInEasing))
                },
                label = "panelMiddle",
            ) { showCopies ->
                if (showCopies) {
                    Copies(clips, Modifier.fillMaxWidth(), copy = { copyText(context, it)?.let(say) }) {
                        claim()
                        bar.sendNote(it)
                        say("Note queued")
                    }
                } else {
                    Things(bar, sets, connected, say, close, open, Modifier.fillMaxWidth(), dragSet)
                }
            }
            More(
                url?.let { { say(if (bar.openLinkOnLaptop(it)) "Opened on the laptop" else "Not sent, the laptop is away") } },
                camera = { capture(context, false)?.let(say) ?: close() },
                scan = { capture(context, true)?.let(say) ?: close() },
                note = {
                    start(context, Intent(MainActivity.COMPOSE_NOTE).setClassName(context, MainActivity.SHORTCUTS)
                        .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP))?.let(say) ?: close()
                },
                folder = {
                    start(context, Intent().setClassName(context, ShareActivity.FOLDER)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK))
                        ?.let(say) ?: close()
                },
                copies = { copies = !copies },
                copiesShown = copies,
                quiet = {
                    bar.setQuiet(it)
                    close()
                },
            )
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

/** Carries the panel wherever it is taken hold of; only the button at its end does something else. */
@OptIn(ExperimentalComposeUiApi::class)
@Composable
private fun Header(
    laptop: String,
    state: String,
    connected: Boolean,
    news: Boolean,
    carry: (MotionEvent) -> Boolean,
    open: () -> Unit,
) = Box(Modifier.fillMaxWidth()) {
    // Or a carry to the other edge would be taken for the swipe that closes the panel.
    val alone = remember { RequestDisallowInterceptTouchEvent() }
    Column(
        Modifier.fillMaxWidth().pointerInteropFilter(alone) {
            if (it.actionMasked == MotionEvent.ACTION_DOWN) alone(true)
            carry(it)
        },
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(Modifier.padding(top = 6.dp).size(width = 32.dp, height = 4.dp).background(Fill2, CircleShape))
        Row(
            Modifier.fillMaxWidth().heightIn(min = 54.dp).padding(start = 16.dp, end = 60.dp, top = 4.dp, bottom = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Image(painterResource(if (connected) R.drawable.ic_mark else R.drawable.ic_mark_off), null, Modifier.size(24.dp))
            Column(Modifier.padding(start = 12.dp)) {
                Text(laptop, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(
                    state,
                    Modifier.semantics { if (news) liveRegion = LiveRegionMode.Polite },
                    style = MaterialTheme.typography.bodySmall,
                    color = Ink2,
                    maxLines = 2,
                )
            }
        }
    }
    IconButton(open, Modifier.align(Alignment.CenterEnd).padding(end = 8.dp).size(48.dp)) {
        Icon(painterResource(R.drawable.ic_sliders_horizontal), "Open Trey", Modifier.size(20.dp))
    }
}

/** At most four, always in the same place. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Pinned(sets: List<List<BarItem>>, open: (BarItem) -> Unit, drag: (List<BarItem>, android.graphics.Bitmap?) -> Unit) {
    val px = with(LocalDensity.current) { 40.dp.roundToPx() }
    Row(
        Modifier.fillMaxWidth().height(56.dp).padding(horizontal = 16.dp, vertical = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        for (set in sets.take(4)) {
            val item = set.last()
            val whole = set.filter { it.direction == Direction.ToLaptop || it.state == ItemState.Done }
            val picture = item.uri.takeIf { item in whole && (item.kind == Kind.Photo || item.kind == Kind.Video) }
            Box(
                Modifier
                    .size(48.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(Fill1)
                    .combinedClickable(
                        role = Role.Button,
                        onClickLabel = if (item.kind == Kind.Text) "Copy" else "Open",
                        onLongClickLabel = "Drag",
                        onLongClick = {
                            if (whole.isNotEmpty()) drag(whole, picture?.let { Thumbs.cached(Thumbs.key(it, px)) }?.asAndroidBitmap())
                        },
                        onClick = { if (whole.isNotEmpty()) open(whole.last()) },
                    )
                    .semantics { contentDescription = "Pinned, ${set.title()}" },
                contentAlignment = Alignment.Center,
            ) {
                Thumb(picture, px, Modifier.matchParentSize()) {
                    Icon(painterResource(item.kind.icon), null, Modifier.size(20.dp))
                }
            }
        }
    }
}

@Composable
private fun LaptopStrip(info: LaptopInfo, command: (String) -> Unit) = Row(
    Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(start = 16.dp, end = 8.dp),
    verticalAlignment = Alignment.CenterVertically,
) {
    Text(
        info.title.takeIf { info.media && it.isNotBlank() } ?: "Laptop",
        Modifier.weight(1f),
        style = MaterialTheme.typography.bodySmall,
        color = Ink2,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
    )
    Action(if (info.playing) R.drawable.ic_pause else R.drawable.ic_play, "Play or pause") { command("play-pause") }
    Action(R.drawable.ic_skip_forward, "Next") { command("next") }
    Action(if (info.muted) R.drawable.ic_volume_x else R.drawable.ic_volume_2, if (info.muted) "Unmute" else "Mute") { command("mute") }
    Action(R.drawable.ic_lock, "Lock the laptop") { command("lock") }
}

@Composable
private fun Action(icon: Int, label: String, click: () -> Unit) = IconButton(click, Modifier.size(width = 36.dp, height = 48.dp)) {
    Icon(painterResource(icon), label, Modifier.size(20.dp), tint = Ink2)
}

@Composable
private fun Copies(clips: List<ClipItem>, modifier: Modifier, copy: (String) -> Unit, send: (String) -> Unit) {
    if (clips.isEmpty()) {
        Box(Modifier.fillMaxWidth().heightIn(min = 72.dp), contentAlignment = Alignment.Center) {
            Text("Nothing copied yet", style = MaterialTheme.typography.bodyMedium, color = Ink2)
        }
        return
    }
    Column(modifier) {
        for (clip in clips) {
            key(clip.id) {
                Row(
                    Modifier
                        .fillMaxWidth()
                        .clickable(onClickLabel = "Copy", role = Role.Button) { copy(clip.text) }
                        .heightIn(min = 48.dp)
                        .padding(start = 16.dp, end = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(clip.text, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    TextButton({ send(clip.text) }, Modifier.heightIn(min = 48.dp)) { Text("Send") }
                }
            }
        }
    }
}

@Composable
private fun More(
    openLink: (() -> Unit)?,
    camera: () -> Unit,
    scan: () -> Unit,
    note: () -> Unit,
    folder: () -> Unit,
    copies: () -> Unit,
    copiesShown: Boolean,
    quiet: (Long) -> Unit,
) = Row(
    Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(start = 16.dp, end = 16.dp, top = 8.dp),
    horizontalArrangement = Arrangement.spacedBy(8.dp),
) {
    if (openLink != null) PanelButton("Open on laptop", R.drawable.ic_external_link, Modifier, openLink)
    PanelButton("Camera", R.drawable.ic_camera, Modifier, camera)
    PanelButton("Scan", R.drawable.ic_scan_line, Modifier, scan)
    PanelButton("Send as note", R.drawable.ic_file_text, Modifier, note)
    PanelButton("Send folder", R.drawable.ic_file, Modifier, folder)
    PanelButton(if (copiesShown) "Back" else "Copies", R.drawable.ic_clipboard_list, Modifier, copies)
    PanelButton("Quiet 15 min", R.drawable.ic_moon, Modifier) { quiet(15 * 60_000L) }
    PanelButton("Quiet 1 h", R.drawable.ic_moon, Modifier) { quiet(3_600_000L) }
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
    var flying by remember { mutableStateOf(false) }
    val x = remember { FloatArray(1) }
    val label = remember(shot) {
        if (shot.isVideo) "Video, ${day(shot.taken, "d MMMM")}, ${length(shot.lengthMs)}"
        else "Photo, ${day(shot.taken, "d MMMM")}"
    }
    Box(
        Modifier
            .zIndex(if (flying) 1f else 0f)
            .onPlaced { x[0] = it.positionInRoot().x }
            .graphicsLayer {
                val t = leave.value
                translationY = -10.dp.toPx() * minOf(1f, t * 4)
                translationX = (if (right) (PANEL_WIDTH_DP.dp.toPx() - x[0]) else -(x[0] + size.width)) * t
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
                        flying = true
                        try {
                            if (android.animation.ValueAnimator.areAnimatorsEnabled()) {
                                leave.animateTo(1f, tween(240, easing = CubicBezierEasing(0.32f, 0f, 0.67f, 0f)))
                            }
                        } finally {
                            // Also when the row was moved on and the tile is gone.
                            send()
                        }
                        back.snapTo(0f)
                        leave.snapTo(0f)
                        flying = false
                        back.animateTo(1f, tween(160))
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

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Things(
    bar: TreyBar,
    sets: List<List<BarItem>>,
    connected: Boolean,
    say: (String) -> Unit,
    close: () -> Unit,
    open: (BarItem) -> Unit,
    modifier: Modifier,
    drag: (List<BarItem>, android.graphics.Bitmap?) -> Unit,
) {
    val context = LocalContext.current
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(sets) {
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
    val px = with(LocalDensity.current) { 40.dp.roundToPx() }
    Column(modifier) {
        for (set in sets) {
            key(set.first().thing) {
                val item = set.last()
                // A file still coming from the laptop is not whole yet.
                val whole = set.filter { it.direction == Direction.ToLaptop || it.state == ItemState.Done }
                val picture = item.uri.takeIf { item in whole && (item.kind == Kind.Photo || item.kind == Kind.Video) }
                val pinned = set.any { it.pinned }
                val pin = {
                    if (!pinned && sets.count { other -> other.any { it.pinned } } >= 4) say("Only 4 can be pinned")
                    else bar.pin(set.first().thing, !pinned)
                }
                // What came from the laptop can go on from here.
                val arrived = whole.lastOrNull()?.takeIf { it.direction == Direction.FromLaptop && it.uri != null }
                Row(
                    Modifier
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
                        .semantics {
                            customActions = listOf(CustomAccessibilityAction(if (pinned) "Unpin" else "Pin") { pin(); true })
                        }
                        .heightIn(min = 56.dp)
                        .padding(start = 16.dp, end = 8.dp, top = 4.dp, bottom = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Thumb(picture, px, Modifier.size(40.dp).clip(RoundedCornerShape(9.dp))) {
                        Icon(painterResource(item.kind.icon), null, Modifier.size(20.dp))
                    }
                    Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                        Text(set.title(), style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
                        Status(set, connected, now)
                    }
                    if (arrived != null) {
                        Action(R.drawable.ic_share_2, "Share") { share(context, whole)?.let(say) ?: close() }
                        if (arrived.kind == Kind.Photo) {
                            Action(R.drawable.ic_download, "Save to Gallery") { bar.saveToGallery(arrived.id) { it?.let(say) } }
                        }
                    }
                    Action(if (pinned) R.drawable.ic_pin_off else R.drawable.ic_pin, if (pinned) "Unpin" else "Pin", pin)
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
