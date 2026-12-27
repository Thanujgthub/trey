package app.trey

import android.app.Activity
import android.app.Application.ActivityLifecycleCallbacks
import android.content.Intent
import android.os.Bundle

/** Debug builds run on DemoBar. `am start -S -n app.trey/.MainActivity --es demo away` picks a scene. */
class DebugTreyApp : TreyApp() {
    private val demo by lazy { DemoBar(this) }
    override val bar: TreyBar get() = demo

    override fun onCreate() {
        super.onCreate()
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(activity: Activity, savedInstanceState: Bundle?) {
                if (activity !is MainActivity) return
                val scene = activity.intent.getStringExtra("demo") ?: return
                demo.scene(scene)
                if (scene == "share" && savedInstanceState == null) {
                    activity.startActivity(Intent(activity, ShareDemoActivity::class.java))
                }
            }

            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {}
            override fun onActivityStarted(activity: Activity) {}
            override fun onActivityResumed(activity: Activity) {}
            override fun onActivityPaused(activity: Activity) {}
            override fun onActivityStopped(activity: Activity) {}
            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) {}
            override fun onActivityDestroyed(activity: Activity) {}
        })
    }
}
