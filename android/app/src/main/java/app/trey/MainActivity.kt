package app.trey

import android.app.Activity
import android.app.Application
import android.app.Application.ActivityLifecycleCallbacks
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.lifecycle.lifecycleScope
import app.trey.ui.TreyRoot
import app.trey.ui.capture
import app.trey.ui.secretLine
import app.trey.ui.sendClipboard
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import app.trey.ui.TreyTheme

/** The one place the screens get their TreyBar from. Debug builds can override [bar] with DemoBar (src/debug). */
open class TreyApp : Application() {
    lateinit var live: LiveBar
        private set
    open val bar: TreyBar get() = live

    override fun onCreate() {
        super.onCreate()
        live = LiveBar(this)
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityResumed(activity: Activity) {
                if (activity is MainActivity) live.front = true
                live.screen(true)
            }

            override fun onActivityPaused(activity: Activity) {
                if (activity is MainActivity) live.front = false
                live.screen(false)
            }

            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {}
            override fun onActivityStarted(activity: Activity) {}
            override fun onActivityStopped(activity: Activity) {}
            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) {}
            override fun onActivityDestroyed(activity: Activity) {}
        })
        live.startLink()
    }
}

class MainActivity : ComponentActivity() {
    companion object {
        /** A second name for this screen that only Trey itself and its shortcuts can start. */
        const val SHORTCUTS = "app.trey.Shortcuts"
        const val SEND_CLIPBOARD = "app.trey.action.SEND_CLIPBOARD"
        private const val LAST_PHOTO = "app.trey.action.LAST_PHOTO"
        private const val SCAN_DOCUMENT = "app.trey.action.SCAN_DOCUMENT"
        private const val QUIET_15 = "app.trey.action.QUIET_15"
        const val COMPOSE_NOTE = "app.trey.action.COMPOSE_NOTE"

        /** Opens the bar over the app in front, by a screen nobody sees. In a task of its own, so that Trey's own screens stay where they are. */
        fun openPanel(context: Context): Intent = Intent(context, AskActivity::class.java).setAction(AskActivity.OPEN_PANEL).addFlags(
            Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK or
                Intent.FLAG_ACTIVITY_EXCLUDE_FROM_RECENTS or Intent.FLAG_ACTIVITY_NO_ANIMATION,
        )
    }

    // Waits until this screen has the focus. HomeScreen closes what holds it.
    private val shortcut = MutableStateFlow<String?>(null)
    private val composeNote = MutableStateFlow(false)
    private val askSignal = MutableStateFlow(0)

    // The set-up by cable starts Trey with `ask`: Android's question comes once this screen has the focus.
    private var ask = false

    // The service may not have started from the background.
    override fun onResume() {
        super.onResume()
        (application as TreyApp).live.startLink()
        if (hasWindowFocus()) focused()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        wants(intent)
        if (hasWindowFocus()) focused()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) focused()
    }

    /** [again]: Android starts this screen anew with the intent it once had. A shortcut was done then. */
    private fun wants(intent: Intent, again: Boolean = false) {
        if (!again && intent.getBooleanExtra("ask", false)) {
            ask = true
            askSignal.value += 1
        }
        intent.removeExtra("ask")
        if (!again && intent.component?.className == SHORTCUTS) shortcut.value = intent.action
    }

    private fun focused() {
        val action = shortcut.value
        shortcut.value = null
        val app = application as TreyApp
        when (action) {
            QUIET_15 -> {
                app.bar.setQuiet(QUIET_MINUTES)
                tell("Quiet for 15 minutes")
            }
            COMPOSE_NOTE -> composeNote.value = true
            null -> Unit
            else -> if (app.bar.link.value == LinkState.Unpaired) {
                tell("Connect your laptop first")
            } else when (action) {
                SEND_CLIPBOARD ->
                    runCatching { sendClipboard(this, app.bar, ::sendSecret) }.getOrDefault("Could not read the clipboard")?.let(::tell)
                LAST_PHOTO -> app.live.sendLastPhoto(::tell)
                SCAN_DOCUMENT -> capture(this, true)?.let(::tell)
            }
        }
        askNow()
    }

    /** Trey may have started just now, and the laptop needs a moment to come back. */
    private fun sendSecret(text: String): String? {
        val bar = (application as TreyApp).bar
        lifecycleScope.launch {
            withTimeoutOrNull(3000) { bar.link.first { it == LinkState.Connected } }
            tell(secretLine(bar.sendSecret(text)))
        }
        return null
    }

    private fun tell(line: String) = Toast.makeText(this, line, Toast.LENGTH_SHORT).show()

    private fun askNow() {
        if (!ask) return
        ask = false
        val live = (application as TreyApp).live
        if (live.ear.copying() == Copying.Ask) live.askCopying()
    }

    private fun settingsClosed() {
        if (!ask) return
        window?.decorView?.post { if (hasWindowFocus()) focused() }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        // "auto, always dark" keeps the system's scrim behind a three-button bar, so it stays readable over photos.
        enableEdgeToEdge(
            SystemBarStyle.dark(Color.TRANSPARENT),
            SystemBarStyle.auto(Color.TRANSPARENT, Color.TRANSPARENT) { true },
        )
        super.onCreate(savedInstanceState)
        shortcut.value = savedInstanceState?.getString("shortcut")
        composeNote.value = savedInstanceState?.getBoolean("composeNote") == true
        ask = savedInstanceState?.getBoolean("ask") == true
        if (ask) askSignal.value += 1
        wants(intent, again = savedInstanceState != null || intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0)
        val bar = (application as TreyApp).bar
        setContent { TreyTheme { TreyRoot(bar, composeNote, shortcut, askSignal, ::settingsClosed) } }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString("shortcut", shortcut.value)
        outState.putBoolean("composeNote", composeNote.value)
        outState.putBoolean("ask", ask)
    }
}
