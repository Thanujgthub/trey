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

/** False in the build without it. */
fun hasNoteListener(context: Context) =
    runCatching { context.packageManager.getServiceInfo(ComponentName(context, NoteListener::class.java), 0) }.isSuccess

/** Whether codes can be read out of notifications. False in the build without the listener. */
fun mayReadCodes(context: Context): Boolean {
    val listener = ComponentName(context, NoteListener::class.java)
    if (!hasNoteListener(context)) return false
    if (!context.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(listener)) return false
    if (Build.VERSION.SDK_INT < 35) return true
    // Without it Android 15 hides what messages with codes say.
    return runCatching {
        context.getSystemService(AppOpsManager::class.java)
            .unsafeCheckOpNoThrow(SENSITIVE_NOTIFICATIONS, Process.myUid(), context.packageName) == AppOpsManager.MODE_ALLOWED
    }.getOrDefault(true)
}

/** Finds one-time codes and ringing calls in new notifications. Nothing of them is stored or logged. */
class NoteListener : NotificationListenerService() {
    private val live get() = (application as TreyApp).live

    // The notification of the call that rings or continues now.
    private var ringing: String? = null
    private var ongoing: String? = null
    private var lastSent: Pair<Boolean, Boolean> = false to false

    override fun onListenerConnected() {
        connected = true
        live.checkHealth()
    }

    override fun onListenerDisconnected() {
        connected = false
        stopped()
        live.checkHealth()
    }

    override fun onNotificationPosted(posted: StatusBarNotification) {
        // Whatever another app put in there must not end Trey.
        runCatching {
            call(posted)
            look(posted)
        }
    }

    override fun onNotificationRemoved(posted: StatusBarNotification) {
        var changed = false
        if (posted.key == ringing) { ringing = null; changed = true }
        if (posted.key == ongoing) { ongoing = null; changed = true }
        if (changed) sendCall()
    }

    private fun sendCall(from: String = "", app: String = "") {
        val on = ringing != null
        val active = on || ongoing != null
        if (!on && (on to active) == lastSent) return
        lastSent = on to active
        live.call(on, if (on) from else "", if (on) app else "", active)
    }

    private fun stopped() {
        if (ringing == null && ongoing == null) return
        ringing = null
        ongoing = null
        sendCall()
    }

    private fun label(name: String) = runCatching {
        packageManager.getApplicationLabel(packageManager.getApplicationInfo(name, 0)).toString()
    }.getOrDefault("")

    private fun call(posted: StatusBarNotification) {
        val note = posted.notification
        val isCall = note.category == Notification.CATEGORY_CALL
        val type = note.extras.getInt("android.callType")
        val incoming = isCall && when (type) {
            1 -> true // CallStyle's incoming; 2 is one that is answered.
            0 -> note.fullScreenIntent != null
            else -> false
        }
        val answered = isCall && !incoming && (type == 2 || (type == 0 && posted.isOngoing))
        when {
            incoming -> {
                if (posted.key == ongoing) ongoing = null
                if (posted.key != ringing) {
                    ringing = posted.key
                    val caller = note.extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
                    sendCall(caller, label(posted.packageName))
                }
            }
            answered -> {
                val wasRinging = posted.key == ringing
                if (wasRinging) ringing = null
                if (posted.key != ongoing || wasRinging) {
                    ongoing = posted.key
                    sendCall()
                }
            }
            else -> {
                var changed = false
                if (posted.key == ringing) { ringing = null; changed = true }
                if (posted.key == ongoing) { ongoing = null; changed = true }
                if (changed) sendCall()
            }
        }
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
        live.code(posted.key, code, message?.person?.name?.toString() ?: title, label(posted.packageName))
    }

    companion object {
        @Volatile private var connected = false

        /** Android unbinds a listener now and then and does not always come back to it. */
        fun rebind(context: Context) {
            if (connected) return
            val name = ComponentName(context, NoteListener::class.java)
            runCatching {
                if (context.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(name)) {
                    requestRebind(name)
                }
            }
        }
    }
}
