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
import android.content.ClipData
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import app.trey.side.SideBar
import app.trey.ui.fraction
import app.trey.ui.status
import app.trey.ui.things
import app.trey.ui.title
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.transformLatest
import kotlinx.coroutines.launch

private const val CHANNEL = "connection"
private const val ID = 1
private const val JOB = 1
private const val LAST_PHOTO = "app.trey.LAST_PHOTO"
private const val HIDE = "app.trey.HIDE"
private const val SHOW = "app.trey.SHOW"
private const val QUIET = "app.trey.QUIET"
private const val RESUME = "app.trey.RESUME"

/** What the permanent notification shows. percent is null while nothing moves. */
private data class Face(
    val title: String,
    val text: String?,
    val percent: Int?,
    val photos: Boolean,
    val allowed: Boolean,
    val mayDraw: Boolean,
    /** Whether the bar is hidden; null without a bar. */
    val hidden: Boolean?,
    /** The bar shows nothing at the edge: it is opened from here. */
    val opens: Boolean,
    val quiet: Boolean,
    val askCopying: Boolean,
)

/** Keeps the process, and with it the server, alive while paired. */
class LinkService : Service() {
    private val scope = MainScope()
    private val live get() = (application as TreyApp).live
    private val side by lazy { SideBar(this, (application as TreyApp).bar) }
    private var shown: Face? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, "Connection", NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) },
        )
        side.start()
        live.ear.start()
        scope.launch {
            val bar = live
            // Once a minute while quiet, for the minutes left.
            @OptIn(ExperimentalCoroutinesApi::class)
            val quiet = bar.quietUntil.transformLatest { until ->
                emit(until)
                while (until > System.currentTimeMillis()) {
                    delay(60_000)
                    bar.expireQuiet()
                    emit(until)
                }
            }
            val all: List<Flow<Any?>> =
                listOf(bar.items, bar.link, bar.laptop, bar.photoAccess, bar.health, bar.prefs, bar.sideHidden, quiet)
            combine(all) { face() }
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
        if (foreground) {
            shown = face
            // Only now: one that could not be started is tried again.
            running = true
        }
        if (live.peer() == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        when (intent?.action) {
            LAST_PHOTO -> live.sendLastPhoto()
            HIDE -> live.hideSide(true)
            SHOW -> live.hideSide(false)
            STOP_RINGING -> live.stopRinging()
            QUIET -> live.setQuiet(15 * 60_000L)
            RESUME -> live.setQuiet(0)
        }
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        side.stop()
        live.ear.stop()
        live.stopRinging()
        scope.cancel()
        super.onDestroy()
    }

    private fun face(): Face {
        val bar = live
        val health = bar.health.value
        val wanted = bar.prefs.value
        val quiet = (bar.quietUntil.value - System.currentTimeMillis() + 59_999) / 60_000
        val opens = wanted.sideBar && wanted.autoHideSide && health.mayDraw && !bar.sideHidden.value
        fun face(title: String, text: String? = null, percent: Int? = null, askCopying: Boolean = false) = Face(
            if (quiet > 0) "Quiet for $quiet min" else title,
            text, percent, bar.photoAccess.value != PhotoAccess.None,
            // Allowed only now: shown again, the system dropped the first one.
            health.notificationsAllowed, health.mayDraw,
            bar.sideHidden.value.takeIf { wanted.sideBar && health.mayDraw }, opens, quiet > 0, askCopying,
        )
        val sets = things(bar.items.value)
        val moving = sets.firstOrNull { set -> set.any { it.state == ItemState.Moving } }
        if (moving != null) return face(moving.title(), moving.status(true, 0), (moving.fraction() * 100).toInt())
        val name = bar.laptop.value ?: "your laptop"
        if (bar.link.value == LinkState.Connected) {
            val askCopying = quiet <= 0 && wanted.clipboardToLaptop && health.copying == Copying.Ask
            return face(
                "Connected to $name",
                if (askCopying) "Paused by Android. Tap to allow again" else null,
                askCopying = askCopying,
            )
        }
        val waiting = sets.filter { set -> set.any { it.direction == Direction.ToLaptop && it.state == ItemState.Waiting } }
        val more = if (waiting.size > 1) " and ${waiting.size - 1} more" else ""
        // This may be read over a shoulder: what a text says stays inside the app.
        val first = waiting.firstOrNull()?.let { if (it.first().text != null) "a text" else it.title() }
        return face("Looking for $name", first?.let { "Waiting: $it$more" })
    }

    private fun notification(face: Face): Notification {
        val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val quiet = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION
        val app = if (face.askCopying) {
            PendingIntent.getActivity(this, 8, Intent(this, MainActivity::class.java).putExtra("ask", true), flags)
        } else {
            PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), flags)
        }
        val send = if (face.mayDraw) {
            Intent(this, AskActivity::class.java).setAction(AskActivity.SEND).addFlags(quiet or Intent.FLAG_ACTIVITY_MULTIPLE_TASK)
        } else {
            Intent().setClassName(this, ShareActivity.CLIPBOARD)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK)
        }
        val clipboard = PendingIntent.getActivity(this, 1, send, flags)
        val note = NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_mark)
            .setContentTitle(face.title)
            .setContentText(face.text)
            .setContentIntent(app)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            // Three fit beside each other only when they are short.
            .addAction(0, "Clipboard", clipboard)
        if (face.photos) {
            val last = PendingIntent.getForegroundService(this, 2, Intent(this, LinkService::class.java).setAction(LAST_PHOTO), flags)
            note.addAction(0, "Last photo", last)
        }
        fun action(code: Int, name: String, label: String) = note.addAction(
            0, label, PendingIntent.getForegroundService(this, code, Intent(this, LinkService::class.java).setAction(name), flags),
        )
        val hidden = face.hidden
        // While quiet the bar is away anyway.
        if (face.quiet) {
            action(5, RESUME, "Resume")
        } else if (face.opens) {
            // In the place of "Hide the bar": three fit, and it is out of sight already.
            note.addAction(0, "Open bar", PendingIntent.getActivity(this, 7, MainActivity.openPanel(this), flags))
        } else if (hidden != null) {
            action(4, if (hidden) SHOW else HIDE, if (hidden) "Show the bar" else "Hide the bar")
        }
        // Android shows three at most.
        if (!face.quiet && (!face.photos || hidden == null)) action(6, QUIET, "Quiet 15 min")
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
        const val STOP_RINGING = "app.trey.STOP_RINGING"

        private var running = false

        fun start(context: Context) {
            // A second start would bring back a notification the owner swiped away.
            if (running) return
            // Refused from the background without the battery exemption; the server then lives as long as the process.
            runCatching { context.startForegroundService(Intent(context, LinkService::class.java)) }
        }

        /** The permission to read [uris] was given to a screen and ends with it. The service gets it too and stays. */
        fun hold(context: Context, uris: List<Uri>) {
            val intent = Intent(context, LinkService::class.java).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            intent.clipData = ClipData.newRawUri(null, uris[0]).also { clip -> uris.drop(1).forEach { clip.addItem(ClipData.Item(it)) } }
            val given = runCatching { context.startForegroundService(intent) }.isSuccess
            // One that may not be passed on spoils the whole list.
            if (!given && uris.size > 1) uris.chunked((uris.size + 1) / 2).forEach { hold(context, it) }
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
        (application as TreyApp).live.startLink()
        NoteListener.rebind(this)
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
