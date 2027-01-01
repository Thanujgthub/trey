package app.trey

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.util.Size
import app.trey.ui.status
import app.trey.ui.thing
import app.trey.ui.title

private const val CHANNEL = "laptop"

/** What arrived from the laptop while Trey was not on screen. */
class Notices(private val context: Context) {
    private val manager = context.getSystemService(NotificationManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val soon = HashSet<String>()

    private fun build(title: String, text: String): Notification.Builder {
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL, "From laptop", NotificationManager.IMPORTANCE_DEFAULT).apply {
                setSound(null, null)
                enableVibration(false)
            },
        )
        return Notification.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_mark)
            .setContentTitle(title)
            .setContentText(text)
            .setAutoCancel(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(open(Intent(context, MainActivity::class.java)))
    }

    private fun open(intent: Intent): PendingIntent = PendingIntent.getActivity(
        context, intent.filterHashCode(), intent, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    /** [together] gives what came of its batch so far. */
    fun arrived(item: BarItem, together: () -> List<BarItem>) {
        if (item.thing == item.id) return one(item)
        // Not for each file: there may be thousands.
        synchronized(soon) { if (!soon.add(item.thing)) return }
        main.postDelayed({
            synchronized(soon) { soon.remove(item.thing) }
            val set = together()
            if (set.isNotEmpty()) manager.notify(item.thing, 1, build(set.title(), "From laptop").build())
        }, 1000)
    }

    private fun one(item: BarItem) {
        val note = build(item.name, "From laptop")
        val uri = item.uri
        val text = item.text
        if (uri != null) {
            note.setContentIntent(open(Intent(Intent.ACTION_VIEW).setDataAndType(uri, item.mime).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)))
            if (item.kind == Kind.Photo) {
                runCatching { context.contentResolver.loadThumbnail(uri, Size(1024, 1024), null) }.getOrNull()
                    ?.let { note.setStyle(Notification.BigPictureStyle().bigPicture(it)).setLargeIcon(it) }
            }
        } else if (text != null) {
            note.style = Notification.BigTextStyle().bigText(text.take(2000))
            note.setContentText(text.take(200)).setContentTitle("From laptop")
            if (item.kind == Kind.Link) {
                val link = Uri.parse(text.trim()).normalizeScheme()
                // The text comes from the other device: only web links may start an activity.
                if (link.scheme == "http" || link.scheme == "https") {
                    note.setContentIntent(open(Intent(Intent.ACTION_VIEW, link).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)))
                }
            }
        }
        manager.notify(item.id, 1, note.build())
    }

    fun capture(scan: Boolean) {
        val intent = Intent(context, CaptureActivity::class.java).putExtra(CaptureActivity.SCAN, scan)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val title = if (scan) "Laptop wants a scan" else "Laptop wants a photo"
        manager.notify("capture", 3, build(title, "Tap to take it").setContentIntent(open(intent)).setTimeoutAfter(60_000).build())
    }

    /** One for a whole batch: the reason is mostly the same. */
    fun failed(item: BarItem) {
        manager.notify(item.thing, 2, build(item.name, item.status(true, System.currentTimeMillis())).build())
    }

    fun clear() {
        for (note in manager.activeNotifications) if (note.notification.channelId == CHANNEL) manager.cancel(note.tag, note.id)
    }
}
