package app.trey.ui

import android.content.Context
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.VisibilityThreshold
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.Copying
import app.trey.LinkState
import app.trey.PhotoAccess
import app.trey.Side
import app.trey.SideSize
import app.trey.TreyBar

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsSheet(bar: TreyBar, close: () -> Unit) {
    val prefs by bar.prefs.collectAsStateWithLifecycle()
    val health by bar.health.collectAsStateWithLifecycle()
    val laptop by bar.laptop.collectAsStateWithLifecycle()
    val link by bar.link.collectAsStateWithLifecycle()
    val access by bar.photoAccess.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val version = remember { context.packageManager.getPackageInfo(context.packageName, 0).versionName }
    var sure by remember { mutableStateOf(false) }

    ModalBottomSheet(
        close,
        containerColor = Black,
        shape = RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp),
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
    ) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp)) {
            val setup = "Needs Set up on the laptop once: press Set up in Trey."
            val askCopying = prefs.clipboardToLaptop && health.copying == Copying.Ask
            val copying = when (health.copying) {
                Copying.On -> null
                Copying.Ask -> "Paused by Android. Tap to allow again"
                Copying.Late -> "Arrives when you leave the app you copied in."
                Copying.Cable -> setup
            }
            Toggle(
                "Copy here, paste on the laptop",
                prefs.clipboardToLaptop,
                copying,
                onWhyClick = if (askCopying) { { bar.askCopying() } } else null,
            ) { bar.update(prefs.copy(clipboardToLaptop = it)) }
            Toggle("Copy on the laptop, paste here", prefs.clipboardFromLaptop) { bar.update(prefs.copy(clipboardFromLaptop = it)) }
            Toggle("Save laptop pictures", prefs.saveLaptopPictures, "Pictures copied on the laptop go to Pictures/Trey.") {
                bar.update(prefs.copy(saveLaptopPictures = it))
            }
            Toggle("Open links by themselves", prefs.autoOpenLinks, "Only while Trey is in front.") {
                bar.update(prefs.copy(autoOpenLinks = it))
            }
            Toggle(
                "My photos on the laptop", prefs.shotsOnLaptop,
                "Allow photos to see them here".takeIf { access == PhotoAccess.None },
            ) { bar.update(prefs.copy(shotsOnLaptop = it)) }
            Toggle("Codes on the laptop", prefs.codesOnLaptop, setup.takeIf { !health.codes }) { bar.update(prefs.copy(codesOnLaptop = it)) }
            Toggle(
                "Bar at the edge", prefs.sideBar,
                when {
                    !health.mayDraw -> "Needs Display over other apps"
                    prefs.autoHideSide -> "Shows when you drag, receive, or tap the tile."
                    prefs.doubleTapOpen -> "Double-tap to open. Hold to move."
                    else -> "Tap to open. Hold to move."
                },
            ) { bar.update(prefs.copy(sideBar = it)) }
            val reduced = reducedMotion()
            val expandSpec = if (reduced) fadeIn(tween(120)) else expandVertically(openSpring(IntSize.VisibilityThreshold)) + fadeIn(tween(180, easing = FastOutSlowInEasing))
            val shrinkSpec = if (reduced) fadeOut(tween(80)) else shrinkVertically(closeSpring(IntSize.VisibilityThreshold)) + fadeOut(tween(120, easing = FastOutSlowInEasing))
            AnimatedVisibility(prefs.sideBar, enter = expandSpec, exit = shrinkSpec) {
                Column {
                    Choice(Side.entries, prefs.side) { bar.update(prefs.copy(side = it)) }
                    Toggle("Auto-hide until needed", prefs.autoHideSide, subtitle = "Open it from the notification or the Trey Edge Bar tile.") {
                        bar.update(prefs.copy(autoHideSide = it))
                    }
                    AnimatedVisibility(!prefs.autoHideSide, enter = expandSpec, exit = shrinkSpec) {
                        Column {
                            Choice(SideSize.entries, prefs.sideSize) { bar.update(prefs.copy(sideSize = it)) }
                            Toggle("Double-tap to open", prefs.doubleTapOpen, subtitle = "Prevents accidental opens when holding the edge.") {
                                bar.update(prefs.copy(doubleTapOpen = it))
                            }
                            Toggle("Swipe to open", prefs.swipeOpen, "Back does not work on the strip the bar covers.") {
                                bar.update(prefs.copy(swipeOpen = it))
                            }
                        }
                    }
                }
            }
            Setting(
                "Run in the background",
                if (health.mayRunInBackground) "Allowed" else "Not allowed",
                if (health.mayRunInBackground) Modifier else Modifier.clickable { allowBackground(context) },
            )
            if (hasAutoLaunch) {
                Setting("Auto launch", "Lets Trey start by itself", Modifier.clickable { openAutoLaunch(context) })
            }
            Setting(
                "Display over other apps",
                if (health.mayDraw) "Allowed" else "Not allowed",
                if (health.mayDraw) Modifier else Modifier.clickable { allowDrawing(context) },
            )
            // Asking takes its own line for the buttons, or large text breaks the laptop's name apart.
            Row(Modifier.padding(horizontal = 24.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f).padding(end = 8.dp)) {
                    Text(
                        if (sure) "Forget ${laptop.orEmpty()}?" else laptop.orEmpty(),
                        style = MaterialTheme.typography.bodyLarge,
                    )
                    Text(
                        if (link == LinkState.Connected) "Connected" else "Not connected",
                        style = MaterialTheme.typography.bodyMedium,
                        color = Ink2,
                    )
                }
                if (!sure) FilledTonalButton({ sure = true }, Modifier.heightIn(min = 48.dp)) { Text("Forget") }
            }
            AnimatedVisibility(sure, enter = expandSpec, exit = shrinkSpec) {
                Row(
                    Modifier.fillMaxWidth().padding(horizontal = 24.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
                ) {
                    FilledTonalButton({ sure = false }, Modifier.heightIn(min = 48.dp)) { Text("No") }
                    Button(
                        {
                            context.getSharedPreferences("ui", Context.MODE_PRIVATE).edit().remove(KEEP_ALIVE_CLOSED).apply()
                            close()
                            bar.forget()
                        },
                        Modifier.heightIn(min = 48.dp),
                    ) { Text("Forget") }
                }
            }
            Text(
                "Trey $version",
                Modifier.padding(horizontal = 24.dp, vertical = 12.dp),
                style = MaterialTheme.typography.bodySmall,
                color = Ink3,
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun <T : Enum<T>> Choice(all: List<T>, picked: T, pick: (T) -> Unit) =
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 4.dp)) {
        all.forEach { one ->
            SegmentedButton(
                picked == one,
                { pick(one) },
                SegmentedButtonDefaults.itemShape(one.ordinal, all.size),
                Modifier.heightIn(min = 48.dp),
                // Without the tick all the words fit at large text.
                icon = {},
            ) {
                Text(
                    one.name,
                    maxLines = 1,
                    softWrap = false,
                    autoSize = TextAutoSize.StepBased(minFontSize = 10.sp, maxFontSize = MaterialTheme.typography.labelLarge.fontSize),
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }

@Composable
private fun Toggle(
    label: String,
    on: Boolean,
    why: String? = null,
    subtitle: String? = null,
    onWhyClick: (() -> Unit)? = null,
    change: (Boolean) -> Unit,
) {
    val action = onWhyClick.takeIf { on && why != null }
    Row(
        Modifier
            .fillMaxWidth()
            .then(if (action == null) Modifier.toggleable(on, role = Role.Switch, onValueChange = change) else Modifier)
            .heightIn(min = 64.dp)
            .padding(horizontal = 24.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(
            Modifier
                .weight(1f)
                .then(if (action != null) Modifier.heightIn(min = 48.dp).clickable(onClick = action) else Modifier)
                .padding(end = 16.dp),
            verticalArrangement = Arrangement.Center,
        ) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            if (subtitle != null) Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = Ink2)
            // Only what is switched on can be missing something.
            if (why != null && on) {
                Text(why, style = MaterialTheme.typography.bodyMedium, color = if (action != null) Ink else Ink2)
            }
        }
        Switch(on, if (action != null) change else null)
    }
}

@Composable
private fun Setting(label: String, state: String, modifier: Modifier) = Column(
    modifier.fillMaxWidth().heightIn(min = 64.dp).padding(horizontal = 24.dp, vertical = 8.dp),
    Arrangement.Center,
) {
    Text(label, style = MaterialTheme.typography.bodyLarge)
    Text(state, style = MaterialTheme.typography.bodyMedium, color = Ink2)
}
