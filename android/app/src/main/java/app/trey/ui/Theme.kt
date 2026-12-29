package app.trey.ui

import android.provider.Settings
import androidx.compose.animation.core.spring
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.animation.Crossfade
import androidx.compose.runtime.getValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.LinkState
import app.trey.Pairing
import app.trey.TreyBar

val Black = Color(0xFF000000)
val Page = Color(0xFF101113)
val Ink = Color(0xFFFFFFFF)
val Ink2 = Color(0x9EFFFFFF)
val Ink3 = Color(0x75FFFFFF)
val Fill1 = Color(0x14FFFFFF)
val Fill2 = Color(0x1FFFFFFF)
val Live = Color(0xFF5FE3A1)
val Fail = Color(0xFFFF7A6B)

private val colors = darkColorScheme(
    primary = Ink,
    onPrimary = Black,
    secondaryContainer = Fill2,
    onSecondaryContainer = Ink,
    background = Page,
    onBackground = Ink,
    surface = Black,
    onSurface = Ink,
    onSurfaceVariant = Ink2,
    surfaceVariant = Fill1,
    surfaceContainerLowest = Black,
    surfaceContainerLow = Black,
    surfaceContainer = Color(0xFF1C1C1E),
    surfaceContainerHigh = Color(0xFF1C1C1E),
    surfaceContainerHighest = Color(0xFF2E2E30),
    outline = Ink3,
    outlineVariant = Fill2,
    error = Fail,
)

@Composable
fun TreyTheme(content: @Composable () -> Unit) = MaterialTheme(colorScheme = colors) {
    CompositionLocalProvider(LocalContentColor provides Ink, content = content)
}

@Composable
fun TreyRoot(
    bar: TreyBar,
    composeNote: kotlinx.coroutines.flow.MutableStateFlow<Boolean>,
    shortcut: kotlinx.coroutines.flow.StateFlow<String?>,
) {
    val link by bar.link.collectAsStateWithLifecycle()
    val pairing by bar.pairing.collectAsStateWithLifecycle()
    // While paired it is the same laptop asking again, after it has forgotten this phone.
    Crossfade(link == LinkState.Unpaired || pairing is Pairing.Compare, label = "root") { asked ->
        if (asked) PairScreen(bar) else HomeScreen(bar, composeNote, shortcut)
    }
}

/** True when the system animator scale is 0: cross-fade only, nothing travels. */
@Composable
fun reducedMotion(): Boolean {
    val resolver = LocalContext.current.contentResolver
    return remember { Settings.Global.getFloat(resolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f }
}

// DESIGN.md gives response and damping; stiffness is (2 pi / response) squared.
fun <T> openSpring(visibilityThreshold: T? = null) = spring(0.86f, 341f, visibilityThreshold)
fun <T> closeSpring(visibilityThreshold: T? = null) = spring(1f, 584f, visibilityThreshold)
