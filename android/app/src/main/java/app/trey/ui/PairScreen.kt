package app.trey.ui

import android.app.Activity
import android.os.Build
import android.provider.Settings
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.Pairing
import app.trey.R
import app.trey.TreyBar

@Composable
fun PairScreen(bar: TreyBar) {
    val pairing by bar.pairing.collectAsStateWithLifecycle()
    val addresses by bar.addresses.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val reduced = reducedMotion()
    LifecycleStartEffect(bar) {
        if (bar.pairing.value == Pairing.Closed) bar.openPairing()
        // A rotation is not leaving: closing then would drop the number on screen.
        onStopOrDispose { if ((context as? Activity)?.isChangingConfigurations != true) bar.closePairing() }
    }
    val phone = remember {
        Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL
    }

    Box(Modifier.fillMaxSize().glassPage()) {
        BoxWithConstraints(
            Modifier
                .fillMaxWidth()
                .fillMaxSize(0.88f)
                .clip(RoundedCornerShape(bottomStart = 32.dp, bottomEnd = 32.dp))
                .glassSurface()
                .safeDrawingPadding(),
        ) {
            val least = maxHeight
            AnimatedContent(
                pairing,
                Modifier.fillMaxSize(),
                transitionSpec = {
                    val enter = if (reduced) fadeIn(tween(140)) else fadeIn(tween(180, 15, FastOutSlowInEasing)) + slideInVertically(tween(180, 15, FastOutSlowInEasing)) { 16 }
                    (enter togetherWith fadeOut(tween(100, easing = FastOutSlowInEasing))).using(SizeTransform(clip = false))
                },
                // Saying yes changes the page a little, not all of it.
                contentKey = { it::class },
                label = "pair",
            ) { state ->
                Column(
                    Modifier.verticalScroll(rememberScrollState()).heightIn(min = least).fillMaxWidth().padding(32.dp),
                    Arrangement.Center,
                    Alignment.CenterHorizontally,
                ) {
                    when (state) {
                        is Pairing.Compare -> Compare(state, bar)
                        is Pairing.Failed -> {
                            Head(
                                when (state.why) {
                                    "refused" -> "Not connected"
                                    "no" -> "The laptop said no"
                                    "timeout" -> "The laptop did not answer"
                                    else -> "Could not connect"
                                },
                            )
                            Wide("Try again") { bar.openPairing() }
                        }
                        else -> {
                            Image(painterResource(R.drawable.ic_mark), null, Modifier.padding(bottom = 24.dp).size(88.dp))
                            Head("Open Trey on your laptop")
                            Body("The two find each other on the same Wi-Fi.")
                            Text(
                                phone,
                                Modifier.padding(top = 40.dp),
                                style = MaterialTheme.typography.titleMedium,
                                textAlign = TextAlign.Center,
                            )
                            if (addresses.isNotEmpty()) {
                                Text(
                                    addresses.joinToString("\n"),
                                    Modifier.padding(top = 4.dp),
                                    style = MaterialTheme.typography.bodySmall.copy(fontFeatureSettings = "tnum"),
                                    color = Ink3,
                                    textAlign = TextAlign.Center,
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Compare(state: Pairing.Compare, bar: TreyBar) {
    Head("Same number on your laptop?")
    val code = state.code.chunked(3).joinToString(" ")
    // One line at any font scale: the digits must be compared side by side.
    androidx.compose.foundation.text.BasicText(
        code,
        Modifier.padding(vertical = 32.dp).semantics { contentDescription = state.code.toList().joinToString(" ") },
        style = MaterialTheme.typography.displayLarge.copy(
            color = Ink,
            fontWeight = androidx.compose.ui.text.font.FontWeight.SemiBold,
            fontFeatureSettings = "tnum",
        ),
        maxLines = 1,
        softWrap = false,
        autoSize = androidx.compose.foundation.text.TextAutoSize.StepBased(
            maxFontSize = MaterialTheme.typography.displayLarge.fontSize,
        ),
    )
    Body("${state.laptop} wants to connect")
    if (state.saidYes) {
        Text("Waiting for your laptop", Modifier.padding(top = 40.dp), style = MaterialTheme.typography.titleMedium)
    } else {
        Wide("Yes, connect") { bar.answerPairing(true) }
        FilledTonalButton({ bar.answerPairing(false) }, Modifier.padding(top = 10.dp).wide()) { Text("No") }
    }
}

private fun Modifier.wide() = widthIn(max = 360.dp).fillMaxWidth().heightIn(min = 56.dp)

@Composable
private fun Wide(label: String, click: () -> Unit) = Button(click, Modifier.padding(top = 40.dp).wide()) { Text(label) }

@Composable
private fun Head(text: String) = Text(
    text,
    Modifier.semantics { heading() },
    style = MaterialTheme.typography.titleLarge,
    textAlign = TextAlign.Center,
)

@Composable
private fun Body(text: String) = Text(
    text,
    Modifier.padding(top = 10.dp),
    style = MaterialTheme.typography.bodyMedium,
    color = Ink2,
    textAlign = TextAlign.Center,
)
