package app.trey

import android.Manifest
import android.app.Activity
import android.app.Application.ActivityLifecycleCallbacks
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Bundle
import androidx.core.content.ContextCompat
import app.trey.side.SideBar

/**
 * `am start -S -n app.trey/.MainActivity --es demo away` swaps the real bar for DemoBar.
 * With `--es demo side` the screen steps back and the bar at the edge runs on it, told what to do by
 * `am broadcast -a app.trey.DEMO -p app.trey --es do arrive`.
 */
class DebugTreyApp : TreyApp() {
    private var demo: DemoBar? = null
    private var side: SideBar? = null
    override val bar: TreyBar get() = demo ?: live

    override fun onCreate() {
        super.onCreate()
        // The shell may send it, other apps may not.
        ContextCompat.registerReceiver(
            this,
            object : BroadcastReceiver() {
                override fun onReceive(context: Context, intent: Intent) {
                    demo?.act(intent.getStringExtra("do") ?: return)
                }
            },
            IntentFilter("app.trey.DEMO"), Manifest.permission.DUMP, null, ContextCompat.RECEIVER_EXPORTED,
        )
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(activity: Activity, savedInstanceState: Bundle?) {
                if (activity !is MainActivity) return
                val scene = activity.intent.getStringExtra("demo")
                if (scene == null) {
                    if (side != null) return
                    demo = null
                    return
                }
                val bar = demo ?: DemoBar(this@DebugTreyApp).also { demo = it }
                if (scene != "side") {
                    bar.scene(scene)
                    return
                }
                // Only one bar at the edge: not the real one's beside it.
                LinkService.stop(this@DebugTreyApp)
                bar.scene("home")
                (side ?: SideBar(this@DebugTreyApp, bar).also { side = it }).start()
            }

            private fun front(activity: Activity, yes: Boolean) {
                if (activity is MainActivity) demo?.sideAway?.value = yes
            }

            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {}
            override fun onActivityStarted(activity: Activity) {}
            override fun onActivityResumed(activity: Activity) {
                front(activity, true)
                if (activity is MainActivity && activity.intent.getStringExtra("demo") == "side") {
                    activity.intent.removeExtra("demo")
                    activity.window.decorView.post { activity.moveTaskToBack(true) }
                }
            }

            override fun onActivityPaused(activity: Activity) = front(activity, false)
            override fun onActivityStopped(activity: Activity) {}
            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) {}
            override fun onActivityDestroyed(activity: Activity) {}
        })
    }
}
