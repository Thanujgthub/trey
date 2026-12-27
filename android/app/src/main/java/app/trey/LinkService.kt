package app.trey

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import app.trey.ui.fraction
import app.trey.ui.status
import app.trey.ui.things
import app.trey.ui.title
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch

private const val CHANNEL = "connection"
private const val ID = 1
private const val JOB = 1
private const val LAST_PHOTO = "app.trey.LAST_PHOTO"

/** What the permanent notification shows. percent is null while nothing moves. */
private data class Face(val title: String, val text: String?, val percent: Int?, val photos: Boolean)

/** Keeps the process, and with it the server, alive while paired. */
class LinkService : Service() {
    private val scope = MainScope()
    private val live get() = (application as TreyApp).live
    private var shown: Face? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, "Connection", NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) },
        )
        scope.launch {
            val bar = live
            combine(bar.items, bar.link, bar.laptop, bar.photoAccess) { _, _, _, _ -> face() }
                .distinctUntilChanged()
                .conflate()
                .collect {
                    if (shown != null && it != shown) {
                        shown = it
                        getSystemService(NotificationManager::class.java).notify(ID, notification(it))
                    }
                    delay(500)
                }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val face = face()
        val foreground = runCatching {
            startForeground(ID, notification(face), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        }.isSuccess
        if (foreground) shown = face
        if (live.peer() == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        if (intent?.action == LAST_PHOTO) live.sendLastPhoto()
        return START_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    private fun face(): Face {
        val bar = live
        val photos = bar.photoAccess.value != PhotoAccess.None
        val moving = things(bar.items.value).firstOrNull { set -> set.any { it.state == ItemState.Moving } }
        if (moving != null) return Face(moving.title(), moving.status(true, 0), (moving.fraction() * 100).toInt(), photos)
        val name = bar.laptop.value ?: "your laptop"
        val title = if (bar.link.value == LinkState.Connected) "Connected to $name" else "Looking for $name"
        return Face(title, null, null, photos)
    }

    private fun notification(face: Face): Notification {
        val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val app = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), flags)
        val clipboard = PendingIntent.getActivity(
            this, 1,
            Intent().setClassName(this, ShareActivity.CLIPBOARD)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK),
            flags,
        )
        val note = NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_mark)
            .setContentTitle(face.title)
            .setContentText(face.text)
            .setContentIntent(app)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .addAction(0, "Send clipboard", clipboard)
        if (face.photos) {
            val last = PendingIntent.getForegroundService(this, 2, Intent(this, LinkService::class.java).setAction(LAST_PHOTO), flags)
            note.addAction(0, "Send last photo", last)
        }
        if (face.percent != null) {
            if (Build.VERSION.SDK_INT >= 36) {
                note.setStyle(NotificationCompat.ProgressStyle().setProgress(face.percent)).setRequestPromotedOngoing(true)
            } else {
                note.setProgress(100, face.percent, false)
            }
        }
        return note.build()
    }

    companion object {
        fun start(context: Context) {
            // Refused from the background without the battery exemption; the server then lives as long as the process.
            runCatching { context.startForegroundService(Intent(context, LinkService::class.java)) }
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, LinkService::class.java))
            context.getSystemService(JobScheduler::class.java).cancel(JOB)
        }

        /** Brings the service back if the system killed it. */
        fun watch(context: Context) {
            val jobs = context.getSystemService(JobScheduler::class.java)
            if (jobs.getPendingJob(JOB) != null) return
            val job = JobInfo.Builder(JOB, ComponentName(context, WatchJob::class.java))
                .setPeriodic(15 * 60_000L)
                .setPersisted(true)
                .build()
            jobs.schedule(job)
        }
    }
}

class WatchJob : JobService() {
    override fun onStartJob(params: JobParameters): Boolean {
        if ((application as TreyApp).live.peer() != null) LinkService.start(this)
        return false
    }

    override fun onStopJob(params: JobParameters) = false
}

/** After a reboot or an update: the process starting is most of the work. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED && intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        (context.applicationContext as TreyApp).live.startLink()
    }
}
