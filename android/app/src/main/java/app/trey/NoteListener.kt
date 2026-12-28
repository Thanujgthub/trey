package app.trey

import android.app.AppOpsManager
import android.app.Notification
import android.app.NotificationManager
import android.content.ComponentName
import android.content.Context
import android.os.Build
import android.os.Process
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import androidx.core.app.NotificationCompat
import app.trey.core.codeIn

const val SENSITIVE_NOTIFICATIONS = "android:receive_sensitive_notifications"

/** Whether codes can be read out of notifications. False in the build without the listener. */
fun mayReadCodes(context: Context): Boolean {
    val listener = ComponentName(context, NoteListener::class.java)
    if (runCatching { context.packageManager.getServiceInfo(listener, 0) }.isFailure) return false
    if (!context.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(listener)) return false
    if (Build.VERSION.SDK_INT < 35) return true
    // Without it Android 15 hides what messages with codes say.
    return runCatching {
        context.getSystemService(AppOpsManager::class.java)
            .unsafeCheckOpNoThrow(SENSITIVE_NOTIFICATIONS, Process.myUid(), context.packageName) == AppOpsManager.MODE_ALLOWED
    }.getOrDefault(true)
}

/** Finds one-time codes in new notifications. Nothing of them is stored or logged. */
class NoteListener : NotificationListenerService() {
    private val live get() = (application as TreyApp).live

    override fun onListenerConnected() = live.checkHealth()

    override fun onListenerDisconnected() = live.checkHealth()

    override fun onNotificationPosted(posted: StatusBarNotification) {
        // Whatever another app put in there must not end Trey.
        runCatching { look(posted) }
    }

    private fun look(posted: StatusBarNotification) {
        val note = posted.notification
        if (posted.packageName == packageName || posted.isOngoing) return
        if (note.flags and Notification.FLAG_GROUP_SUMMARY != 0) return
        val now = System.currentTimeMillis()
        if (now - posted.postTime > 60_000) return
        val message = NotificationCompat.MessagingStyle.extractMessagingStyleFromNotification(note)?.messages?.lastOrNull()
        // An old message posted again.
        if (message != null && message.timestamp > 0 && now - message.timestamp > 60_000) return
        fun extra(key: String) = note.extras.getCharSequence(key)?.toString()
        val title = extra(Notification.EXTRA_TITLE).orEmpty()
        val body = message?.text?.toString() ?: extra(Notification.EXTRA_BIG_TEXT) ?: extra(Notification.EXTRA_TEXT) ?: return
        val code = codeIn(body) ?: codeIn("$title $body") ?: return
        val app = runCatching {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(posted.packageName, 0)).toString()
        }.getOrDefault("")
        live.code(posted.key, code, message?.person?.name?.toString() ?: title, app)
    }
}
