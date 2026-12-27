package app.trey

import android.graphics.Color
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import app.trey.ui.EdgeBar
import app.trey.ui.Thumbs
import app.trey.ui.TreyTheme
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull

/** Demo entry for the share screen. */
class ShareDemoActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.dark(Color.TRANSPARENT), SystemBarStyle.dark(Color.TRANSPARENT))
        super.onCreate(savedInstanceState)
        val bar = (application as TreyApp).bar
        setContent {
            TreyTheme {
                var shot by remember { mutableStateOf<Shot?>(null) }
                var progress by remember { mutableStateOf<Float?>(0f) }
                var thumb by remember { mutableStateOf<androidx.compose.ui.graphics.ImageBitmap?>(null) }
                LaunchedEffect(Unit) {
                    shot = withTimeoutOrNull(500) { bar.shots.first { it.isNotEmpty() }.first() }
                    thumb = shot?.let { Thumbs.load(contentResolver, it.uri, 160) }
                    for (step in 1..20) {
                        delay(120)
                        progress = step / 20f
                    }
                    progress = null
                }
                EdgeBar(
                    title = shot?.name ?: "Resume final.pdf",
                    status = progress?.let { "${(it * 100).toInt()}%, 18 MB/s" } ?: "On your laptop",
                    thumb = thumb,
                    progress = progress,
                    onGone = ::finish,
                )
            }
        }
    }
}
