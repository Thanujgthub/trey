package app.trey

import android.app.Activity
import android.app.Application
import android.app.Application.ActivityLifecycleCallbacks
import android.graphics.Color
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import app.trey.ui.TreyRoot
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
            }

            override fun onActivityPaused(activity: Activity) {
                if (activity is MainActivity) live.front = false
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
