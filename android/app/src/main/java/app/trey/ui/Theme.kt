package app.trey.ui

import android.app.ActivityManager
import android.content.Context
import android.database.ContentObserver
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.unit.dp
import androidx.compose.ui.platform.LocalContext
import androidx.compose.animation.Crossfade
import androidx.compose.runtime.getValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.LinkState
import app.trey.Pairing
import app.trey.TreyBar

val Black = Color(0xFF151518)
val Page = Color(0xFF080809)
val Ink = Color(0xFFFFFFFF)
val Ink2 = Color(0xFFC5C5CB)
val Ink3 = Color(0xFFA3A3AA)
val Fill1 = Color(0x14FFFFFF)
val Fill2 = Color(0xFF2C2C30)
val Live = Color(0xFF5FE3A1)
val Fail = Color(0xFFFF7A6B)

// Tinted material, not a blur of the app's own content. Brushes are shared, not allocated per frame.
val GlassTintArgb = intArrayOf(0xF5222226.toInt(), 0xF00D0D10.toInt(), 0xF619191D.toInt())
val GlassRimArgb = intArrayOf(0x80FFFFFF.toInt(), 0x24FFFFFF, 0x48FFFFFF)
private val glassTint = GlassTintArgb.map(::Color)
private val glassRim = GlassRimArgb.map(::Color)
fun glassBrush(top: Float = 0f, bottom: Float = Float.POSITIVE_INFINITY) =
    Brush.verticalGradient(glassTint, startY = top, endY = bottom)
fun glassRimBrush(top: Float = 0f, bottom: Float = Float.POSITIVE_INFINITY) =
    Brush.verticalGradient(glassRim, startY = top, endY = bottom)
val Glass = glassBrush()
val GlassLine = glassRimBrush()
private val PageGlow = Brush.linearGradient(listOf(Color(0xFF141416), Page, Color(0xFF0C0C0E)))

private val LocalGlassEffects = compositionLocalOf { true }
private val LocalReducedMotion = compositionLocalOf { false }

/** Prefer opaque material on low-memory devices and when high-contrast text is requested. */
@Composable
fun glassEffectsEnabled(): Boolean = LocalGlassEffects.current

@Composable
private fun rememberGlassEffects(): Boolean {
    val context = LocalContext.current
    val lowRam = remember(context) {
        context.getSystemService(ActivityManager::class.java).isLowRamDevice
    }
    val resolver = context.contentResolver
    var highContrast by remember(resolver) {
        mutableStateOf(Settings.Secure.getInt(resolver, "high_text_contrast_enabled", 0) != 0)
    }
    DisposableEffect(resolver, lowRam) {
        if (lowRam) return@DisposableEffect onDispose {}
        val uri = Settings.Secure.getUriFor("high_text_contrast_enabled") ?: return@DisposableEffect onDispose {}
        val observer = object : ContentObserver(Handler(Looper.getMainLooper())) {
            override fun onChange(selfChange: Boolean) {
                highContrast = Settings.Secure.getInt(resolver, "high_text_contrast_enabled", 0) != 0
            }
        }
        resolver.registerContentObserver(uri, false, observer)
        onDispose { resolver.unregisterContentObserver(observer) }
    }
    return !lowRam && !highContrast
}

fun isReducedMotion(context: Context): Boolean =
    Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f

@Composable
private fun rememberReducedMotion(): Boolean {
    val context = LocalContext.current
    val resolver = context.contentResolver
    var reduced by remember(resolver) {
        mutableStateOf(isReducedMotion(context))
    }
    DisposableEffect(resolver) {
        val uri = Settings.Global.getUriFor(Settings.Global.ANIMATOR_DURATION_SCALE) ?: return@DisposableEffect onDispose {}
        val observer = object : ContentObserver(Handler(Looper.getMainLooper())) {
            override fun onChange(selfChange: Boolean) {
                reduced = isReducedMotion(context)
            }
        }
        resolver.registerContentObserver(uri, false, observer)
        onDispose { resolver.unregisterContentObserver(observer) }
    }
    return reduced
}

/** Draw inside the caller's clip so highlights cannot escape rounded corners or overlay masks. */
@Composable
fun Modifier.glassSurface(): Modifier {
    val effects = glassEffectsEnabled()
    return drawWithCache {
        onDrawBehind {
            if (effects) {
                drawRect(Glass)
            } else drawRect(Black)
        }
    }
}

@Composable
fun Modifier.glassPage(): Modifier {
    val effects = glassEffectsEnabled()
    return drawWithCache { onDrawBehind { if (effects) drawRect(PageGlow) else drawRect(Page) } }
}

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
    surfaceContainer = Color(0xFF1A1A1D),
    surfaceContainerHigh = Color(0xFF232326),
    surfaceContainerHighest = Color(0xFF2E2E32),
    outline = Ink3,
    outlineVariant = Fill2,
    error = Fail,
)

@Composable
fun TreyTheme(content: @Composable () -> Unit) {
    val glass = rememberGlassEffects()
    val reduced = rememberReducedMotion()
    MaterialTheme(colorScheme = colors) {
        CompositionLocalProvider(
            LocalContentColor provides Ink,
            LocalGlassEffects provides glass,
            LocalReducedMotion provides reduced,
            content = content,
        )
    }
}

@Composable
fun TreyRoot(
    bar: TreyBar,
    composeNote: kotlinx.coroutines.flow.MutableStateFlow<Boolean>,
    shortcut: kotlinx.coroutines.flow.StateFlow<String?>,
    ask: kotlinx.coroutines.flow.StateFlow<Int>,
    onSettingsClosed: () -> Unit = {},
) {
    val link by bar.link.collectAsStateWithLifecycle()
    val pairing by bar.pairing.collectAsStateWithLifecycle()
    // While paired it is the same laptop asking again, after it has forgotten this phone.
    val transition = tween<Float>(if (reducedMotion()) 0 else 220, easing = FastOutSlowInEasing)
    Crossfade(link == LinkState.Unpaired || pairing is Pairing.Compare, animationSpec = transition, label = "root") { asked ->
        if (asked) PairScreen(bar) else HomeScreen(bar, composeNote, shortcut, ask, onSettingsClosed)
    }
}

/** True when the system animator scale is 0: cross-fade only, nothing travels. */
@Composable
fun reducedMotion(): Boolean = LocalReducedMotion.current

// Fluid 120Hz-tuned springs: crisp response with minimal overshoot on open, critically damped settle on close.
fun <T> openSpring(visibilityThreshold: T? = null) = spring(0.88f, 380f, visibilityThreshold)
fun <T> closeSpring(visibilityThreshold: T? = null) = spring(1f, 520f, visibilityThreshold)
