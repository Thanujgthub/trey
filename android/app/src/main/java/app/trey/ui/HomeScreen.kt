package app.trey.ui

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import android.provider.Settings
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.VisibilityThreshold
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Button
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.AbsoluteAlignment
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalAccessibilityManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.CaptureAsk
import app.trey.Copying
import app.trey.Direction
import app.trey.LinkState
import app.trey.LiveBar
import app.trey.ShareActivity
import app.trey.noteBody
import app.trey.PhotoAccess
import app.trey.R
import app.trey.Shot
import app.trey.TreyBar
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

/** The cards under the bar, one at a time. */
private enum class Asks { Ringing, Capture, Stay, Bar, Cable }

private class Flight(val image: ImageBitmap?, val from: Offset, val side: Int)

@Composable
fun HomeScreen(
    bar: TreyBar,
    composeNote: MutableStateFlow<Boolean>,
    shortcut: StateFlow<String?>,
    ask: StateFlow<Int>,
    onSettingsClosed: () -> Unit = {},
) {
    val link by bar.link.collectAsStateWithLifecycle()
    val laptop by bar.laptop.collectAsStateWithLifecycle()
    val items by bar.items.collectAsStateWithLifecycle()
    val shots by bar.shots.collectAsStateWithLifecycle()
    val access by bar.photoAccess.collectAsStateWithLifecycle()
    val health by bar.health.collectAsStateWithLifecycle()
    val prefs by bar.prefs.collectAsStateWithLifecycle()
    val ringing by bar.ringing.collectAsStateWithLifecycle()
    LifecycleResumeEffect(bar) {
        bar.refresh()
        onPauseOrDispose {}
    }

    val context = LocalContext.current
    val haptic = LocalHapticFeedback.current
    val reduced = reducedMotion()
    val scope = rememberCoroutineScope()

    var selection by rememberSaveable { mutableStateOf(longArrayOf()) }
    val selected = remember(selection) { selection.toSet() }
    BackHandler(selection.isNotEmpty()) { selection = longArrayOf() }
    val openNote by composeNote.collectAsStateWithLifecycle()
    var composing by rememberSaveable { mutableStateOf(false) }
    var note by rememberSaveable { mutableStateOf("") }
    LaunchedEffect(openNote) {
        if (openNote) {
            composing = true
            composeNote.value = false
        }
    }
    BackHandler(composing) { composing = false }
    var settings by rememberSaveable { mutableStateOf(false) }
    // The sheet is a window of its own: while it has the focus, no shortcut or ask is done.
    val pending by shortcut.collectAsStateWithLifecycle()
    LaunchedEffect(pending) { if (pending != null) settings = false }
    val pendingAsk by ask.collectAsStateWithLifecycle()
    LaunchedEffect(pendingAsk) { if (pendingAsk > 0) settings = false }

    val capturing = remember(bar) { (bar as? LiveBar)?.captureAsk ?: MutableStateFlow<CaptureAsk?>(null) }
    val asked by capturing.collectAsStateWithLifecycle()
    // As long as its notification stays, and no longer.
    LaunchedEffect(asked) {
        val ask = asked ?: return@LaunchedEffect
        delay(ask.at + 60_000 - System.currentTimeMillis())
        capturing.value = null
    }

    var message by remember { mutableStateOf<String?>(null) }
    val stay = LocalAccessibilityManager.current?.calculateRecommendedTimeoutMillis(1800, containsText = true) ?: 1800L
    LaunchedEffect(message) {
        if (message != null) {
            delay(stay)
            message = null
        }
    }

    val store = remember { context.getSharedPreferences("ui", Context.MODE_PRIVATE) }
    var cardClosed by remember { mutableStateOf(store.getBoolean(KEEP_ALIVE_CLOSED, false)) }

    // Newest wins: the list is newest first and associateBy keeps the last.
    val sent = remember(items) {
        items.asReversed().filter { it.direction == Direction.ToLaptop && it.uri != null }.associateBy { it.uri }
    }

    val tiles = remember { HashMap<Long, Placed>() }
    val flights = remember { mutableStateListOf<Flight>() }
    val bump = remember { Animatable(0f) }

    fun send(these: List<Shot>) {
        haptic.performHapticFeedback(HapticFeedbackType.Confirm)
        if (!reduced) these.forEach { shot ->
            val tile = tiles[shot.id]?.takeIf { it.at.isAttached } ?: return@forEach
            flights += Flight(Thumbs.cached(Thumbs.key(shot.uri, tile.px)), tile.at.positionInRoot(), tile.at.size.width)
        }
        bar.send(these)
    }

    Box(Modifier.fillMaxSize().glassPage()) {
        Column(Modifier.fillMaxSize()) {
            TopBar(
                bar, items, laptop ?: "your laptop", link == LinkState.Connected,
                settings = { settings = true },
                say = { message = it },
                modifier = Modifier.graphicsLayer {
                    // The bump stretches from the top edge, so the bar never comes off it.
                    transformOrigin = TransformOrigin(0.5f, 0f)
                    scaleY = 1f + bump.value * 4.dp.toPx() / size.height.coerceAtLeast(1f)
                },
            )
            AnimatedContent(
                composing,
                Modifier.fillMaxWidth()
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal))
                    .padding(horizontal = 12.dp),
                transitionSpec = {
                    val enter = if (reduced) fadeIn(tween(140)) else fadeIn(tween(180, 15, FastOutSlowInEasing)) + slideInVertically(tween(180, 15, FastOutSlowInEasing)) { -it / 6 }
                    enter togetherWith fadeOut(tween(100, easing = FastOutSlowInEasing)) using
                        SizeTransform { _, _ -> if (reduced) snap() else openSpring(IntSize.VisibilityThreshold) }
                },
                label = "compose",
            ) { isComposing ->
                if (isComposing) {
                    Column(Modifier.fillMaxWidth()) {
                        OutlinedTextField(
                            note, { note = noteBody(it) }, Modifier.fillMaxWidth(),
                            label = { Text("Note for your laptop") }, minLines = 2, maxLines = 3,
                        )
                        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                            TextButton({ composing = false; note = "" }) { Text("Cancel") }
                            Button(
                                onClick = {
                                    bar.sendNote(note)
                                    note = ""
                                    composing = false
                                    message = "Note queued"
                                },
                                enabled = note.isNotBlank(),
                            ) { Text("Send note") }
                        }
                    }
                } else {
                    Row(Modifier.horizontalScroll(rememberScrollState())) {
                        TextButton({ composing = true }) { Text("Send as note") }
                        TextButton({
                            start(context, android.content.Intent().setClassName(context, ShareActivity.FOLDER))
                                ?.let { message = it }
                        }) { Text("Send folder") }
                    }
                }
            }
            val pinned = remember(items) { things(items).filter { set -> set.any { it.pinned } } }
            if (pinned.isNotEmpty()) {
                val now = remember(items) { System.currentTimeMillis() }
                Row(
                    Modifier.fillMaxWidth()
                        .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal))
                        .horizontalScroll(rememberScrollState())
                        .padding(horizontal = 12.dp, vertical = 4.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    pinned.forEach { set ->
                        key(set.first().thing) {
                            Chip(set, link == LinkState.Connected, now, bar, arrives = { false }, say = { message = it })
                        }
                    }
                }
            }
            val asks = when {
                ringing -> Asks.Ringing
                asked != null -> Asks.Capture
                !cardClosed && !(health.mayRunInBackground && health.notificationsAllowed) -> Asks.Stay
                prefs.sideBar && !health.mayDraw -> Asks.Bar
                prefs.clipboardToLaptop && health.copying == Copying.Cable -> Asks.Cable
                else -> null
            }
            AnimatedContent(
                asks,
                Modifier.fillMaxWidth().windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal)),
                transitionSpec = {
                    val enter = if (reduced) fadeIn(tween(140)) else fadeIn(tween(160, 15, FastOutSlowInEasing)) + slideInVertically(tween(160, 15, FastOutSlowInEasing)) { -it / 6 }
                    enter togetherWith fadeOut(tween(100, easing = FastOutSlowInEasing)) using
                        SizeTransform { _, _ -> if (reduced) snap() else openSpring(IntSize.VisibilityThreshold) }
                },
                label = "card",
            ) { card ->
                val noCopying = { bar.update(prefs.copy(clipboardToLaptop = false)) }
                when (card) {
                    Asks.Ringing -> Card("Your laptop is looking for this phone", null, null) {
                        Button(bar::stopRinging, Modifier.heightIn(min = 48.dp)) { Text("Stop") }
                    }
                    Asks.Capture -> {
                        val scan = asked?.scan == true
                        Card(if (scan) "Laptop wants a scan" else "Laptop wants a photo", null, { capturing.value = null }) {
                            Button(
                                {
                                    capturing.value = null
                                    capture(context, scan)?.let { message = it }
                                },
                                Modifier.heightIn(min = 48.dp),
                            ) { Text(if (scan) "Scan" else "Take photo") }
                        }
                    }
                    Asks.Stay -> KeepAliveCard(health) {
                        cardClosed = true
                        store.edit().putBoolean(KEEP_ALIVE_CLOSED, true).apply()
                    }
                    Asks.Bar -> Card(
                        "Bar at the edge",
                        if (drawingAsked) "Blocked by Android? Open App info, tap the three dots at the top, then Allow restricted settings. After that press Allow."
                        else "Drag things onto it from any app.",
                        { bar.update(prefs.copy(sideBar = false)) },
                    ) {
                        if (drawingAsked) {
                            Button({ start(context, details(context)) }, Modifier.heightIn(min = 48.dp)) { Text("App info") }
                            FilledTonalButton({ allowDrawing(context) }, Modifier.heightIn(min = 48.dp)) { Text("Allow") }
                        } else {
                            Button({ allowDrawing(context) }, Modifier.heightIn(min = 48.dp)) { Text("Allow") }
                        }
                    }
                    Asks.Cable -> Card(
                        "Copy here, paste on the laptop", "Needs Set up on the laptop once: press Set up in Trey.", noCopying,
                    )
                    null -> Spacer(Modifier.fillMaxWidth())
                }
            }
            Photos(
                access, shots.isEmpty(), say = { message = it }, refresh = bar::refresh,
                modifier = Modifier.weight(1f).padding(top = 3.dp)
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal)),
            ) {
                val bottom = WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding()
                val bottomPadding = remember(bottom) { PaddingValues(bottom = bottom + 96.dp) }
                PhotoGrid(
                    shots, sent, selected, tiles,
                    padding = bottomPadding,
                    tap = { shot ->
                        if (selection.isEmpty()) send(listOf(shot))
                        else selection = (if (shot.id in selected) selected - shot.id else selected + shot.id).toLongArray()
                    },
                    hold = { shot ->
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        selection = (selected + shot.id).toLongArray()
                    },
                    loadMore = bar::loadMoreShots,
                    modifier = Modifier.fillMaxSize(),
                )
            }
        }

        val files = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) {
            if (it.isNotEmpty()) bar.send(it)
        }
        Pill(
            message, selection.size,
            clipboard = { message = sendClipboard(context, bar) },
            files = { runCatching { files.launch(arrayOf("*/*")) }.onFailure { message = "No app opens this" } },
            send = {
                send(shots.filter { it.id in selected })
                selection = longArrayOf()
            },
            close = { selection = longArrayOf() },
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom + WindowInsetsSides.Horizontal))
                .padding(12.dp),
        )

        flights.forEach { flight ->
            key(flight) {
                Leaving(flight) {
                    flights.remove(flight)
                    scope.launch {
                        bump.animateTo(1f, tween(90))
                        bump.animateTo(0f, closeSpring())
                    }
                }
            }
        }
    }

    if (settings) {
        SettingsSheet(bar) {
            settings = false
            cardClosed = store.getBoolean(KEEP_ALIVE_CLOSED, false)
        }
        DisposableEffect(Unit) {
            onDispose { onSettingsClosed() }
        }
    }
}

const val KEEP_ALIVE_CLOSED = "keepAliveClosed"

/** The picture going up through the top edge: 260 ms, ease-in, down to 72%. */
@Composable
private fun BoxScope.Leaving(flight: Flight, gone: () -> Unit) {
    val t = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        t.animateTo(1f, tween(240, easing = CubicBezierEasing(0.32f, 0f, 0.67f, 0f)))
        gone()
    }
    val size = with(LocalDensity.current) { flight.side.toDp() }
    // From the left in every language: that is how [Flight.from] counts.
    val modifier = Modifier.align(AbsoluteAlignment.TopLeft).size(size).graphicsLayer {
        translationX = flight.from.x
        translationY = flight.from.y - t.value * (flight.from.y + flight.side)
        scaleX = 1f - 0.28f * t.value
        scaleY = scaleX
    }
    if (flight.image != null) Image(flight.image, null, modifier, contentScale = ContentScale.Crop)
    else Box(modifier.background(Fill2))
}

@Composable
private fun Pill(
    message: String?,
    count: Int,
    clipboard: () -> Unit,
    files: () -> Unit,
    send: () -> Unit,
    close: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val reduced = reducedMotion()
    val glass = glassEffectsEnabled()
    Surface(
        modifier,
        shape = CircleShape,
        color = androidx.compose.ui.graphics.Color.Transparent,
        border = BorderStroke(1.dp, if (glass) GlassLine else SolidColor(Fill2)),
    ) {
        // Selection first: the message must not hide the way out of it.
        AnimatedContent(
            if (count > 0) "#$count" else message.orEmpty(),
            modifier = Modifier.clip(CircleShape).glassSurface(),
            transitionSpec = {
                val rise = if (reduced) fadeIn(tween(140)) else fadeIn(tween(160, 15, FastOutSlowInEasing)) + slideInVertically(tween(160, 15, FastOutSlowInEasing)) { it / 10 }
                rise togetherWith fadeOut(tween(90, easing = FastOutSlowInEasing))
            },
            contentAlignment = Alignment.Center,
            label = "pill",
        ) { state ->
            Row(
                Modifier.heightIn(min = 60.dp).padding(horizontal = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                when {
                    state.startsWith("#") && count > 0 -> {
                        Button(send, Modifier.heightIn(min = 48.dp)) { Text("Send ${state.drop(1)}") }
                        IconButton(close) { Icon(painterResource(R.drawable.ic_x), "Clear selection", Modifier.size(22.dp)) }
                    }
                    state.isNotEmpty() -> Text(
                        state,
                        Modifier.padding(horizontal = 18.dp).semantics { liveRegion = LiveRegionMode.Polite },
                        style = MaterialTheme.typography.labelLarge,
                    )
                    else -> {
                        PillButton("Clipboard", R.drawable.ic_clipboard_paste, clipboard)
                        PillButton("Files", R.drawable.ic_file, files)
                    }
                }
            }
        }
    }
}

@Composable
private fun PillButton(label: String, icon: Int, click: () -> Unit) = TextButton(click, Modifier.heightIn(min = 48.dp)) {
    Icon(painterResource(icon), null, Modifier.padding(start = 6.dp).size(20.dp))
    Spacer(Modifier.width(10.dp))
    Text(label, Modifier.padding(end = 6.dp), color = Ink)
}

private val wanted = when {
    Build.VERSION.SDK_INT >= 34 -> arrayOf(
        Manifest.permission.READ_MEDIA_IMAGES,
        Manifest.permission.READ_MEDIA_VIDEO,
        Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED,
    )
    Build.VERSION.SDK_INT >= 33 -> arrayOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
    else -> arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
} + Manifest.permission.ACCESS_MEDIA_LOCATION // The laptop gets originals, place included.

/** The grid, or what stands in its place while photos are not allowed. */
@Composable
private fun Photos(
    access: PhotoAccess,
    empty: Boolean,
    say: (String) -> Unit,
    refresh: () -> Unit,
    modifier: Modifier,
    grid: @Composable () -> Unit,
) {
    val context = LocalContext.current
    var asked by remember { mutableStateOf(0L) }
    val settings: () -> Unit = {
        Toast.makeText(context, "Choose Permissions, then Photos", Toast.LENGTH_LONG).show()
        start(context, Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null)))
            ?.let(say)
    }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { result ->
        refresh()
        val activity = context as? Activity
        // Refused at once with no rationale: the system will not show the dialog again.
        val blocked = result.isNotEmpty() && result.values.none { it } && SystemClock.elapsedRealtime() - asked < 400 &&
            result.keys.none { activity?.shouldShowRequestPermissionRationale(it) == true }
        if (blocked) settings()
    }
    val request = {
        asked = SystemClock.elapsedRealtime()
        ask.launch(wanted)
    }
    Column(modifier) {
        if (access == PhotoAccess.Some) {
            FlowRow(
                Modifier.fillMaxWidth().padding(start = 24.dp, end = 12.dp),
                Arrangement.SpaceBetween,
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Text("Only the photos you picked", style = MaterialTheme.typography.bodySmall, color = Ink2)
                Row {
                    TextButton(request, Modifier.heightIn(min = 48.dp)) { Text("Pick more") }
                    // Android asks about all photos only once; after that it is a setting.
                    TextButton(settings, Modifier.heightIn(min = 48.dp)) { Text("Show all") }
                }
            }
        }
        if (access == PhotoAccess.None || empty) {
            Column(
                Modifier.fillMaxSize().padding(32.dp),
                Arrangement.Center,
                Alignment.CenterHorizontally,
            ) {
                Text(
                    if (access == PhotoAccess.None) "Allow photos to see them here" else "No photos yet",
                    style = MaterialTheme.typography.bodyLarge,
                    color = Ink2,
                    textAlign = TextAlign.Center,
                )
                if (access == PhotoAccess.None) {
                    Button(request, Modifier.padding(top = 20.dp).heightIn(min = 48.dp)) { Text("Allow photos") }
                }
            }
        } else {
            grid()
        }
    }
}
