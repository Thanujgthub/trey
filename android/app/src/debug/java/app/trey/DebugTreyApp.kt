package app.trey

import android.app.Activity
import android.app.Application.ActivityLifecycleCallbacks
import android.os.Bundle

/** `am start -S -n app.trey/.MainActivity --es demo away` swaps the real bar for DemoBar. */
class DebugTreyApp : TreyApp() {
    private var demo: DemoBar? = null
    override val bar: TreyBar get() = demo ?: live

    override fun onCreate() {
        super.onCreate()
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(activity: Activity, savedInstanceState: Bundle?) {
                if (activity !is MainActivity) return
                val scene = activity.intent.getStringExtra("demo")
                if (scene == null) {
                    demo = null
                    return
                }
                (demo ?: DemoBar(this@DebugTreyApp).also { demo = it }).scene(scene)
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
