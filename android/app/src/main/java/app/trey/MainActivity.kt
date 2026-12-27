package app.trey

import android.app.Application
import android.graphics.Color
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import app.trey.ui.TreyRoot
import app.trey.ui.TreyTheme
import kotlinx.coroutines.flow.MutableStateFlow

/** The one place the screens get their TreyBar from. Debug builds override [bar] with DemoBar (src/debug). */
open class TreyApp : Application() {
    open val bar: TreyBar by lazy { NoBar() }
}

/** Stands in until the plumbing exists, so that release compiles. */
private class NoBar : TreyBar {
    override val link = MutableStateFlow(LinkState.Unpaired)
    override val laptop = MutableStateFlow<String?>(null)
    override val items = MutableStateFlow(emptyList<BarItem>())
    override val shots = MutableStateFlow(emptyList<Shot>())
    override val photoAccess = MutableStateFlow(PhotoAccess.None)
    override val pairing = MutableStateFlow<Pairing>(Pairing.Closed)
    override val prefs = MutableStateFlow(Prefs())
    override val health = MutableStateFlow(Health(mayRunInBackground = true, notificationsAllowed = true))
    override val addresses = MutableStateFlow(emptyList<String>())
    override fun send(shots: List<Shot>) {}
    override fun send(uris: List<Uri>, mime: String?) {}
    override fun sendText(text: String) {}
    override fun cancel(id: String) {}
    override fun retry(id: String) {}
    override fun remove(id: String) {}
    override fun loadMoreShots() {}
    override fun refresh() {}
    override fun openPairing() {}
    override fun closePairing() {}
    override fun answerPairing(yes: Boolean) {}
    override fun forget() {}
    override fun update(prefs: Prefs) {}
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        // "auto, always dark" keeps the system's scrim behind a three-button bar, so it stays readable over photos.
        enableEdgeToEdge(
            SystemBarStyle.dark(Color.TRANSPARENT),
            SystemBarStyle.auto(Color.TRANSPARENT, Color.TRANSPARENT) { true },
        )
        super.onCreate(savedInstanceState)
        val bar = (application as TreyApp).bar
        setContent { TreyTheme { TreyRoot(bar) } }
    }
}
