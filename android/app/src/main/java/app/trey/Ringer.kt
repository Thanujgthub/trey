package app.trey

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.MediaPlayer
import android.media.RingtoneManager
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.VibrationEffect
import android.os.Vibrator

private const val CHANNEL = "ring"
private const val ID = 2
private const val VOLUME = "volume"

/** Makes the phone easy to find. All on the main thread; [changed] says when it starts and ends. */
class Ringer(private val context: Context, private val changed: (Boolean) -> Unit) {
    private val main = Handler(Looper.getMainLooper())
    private val audio = context.getSystemService(AudioManager::class.java)
    private val vibrator = context.getSystemService(Vibrator::class.java)
    private val manager = context.getSystemService(NotificationManager::class.java)
    private val saved = context.getSharedPreferences("ring", Context.MODE_PRIVATE)
    private var ringing = false
    private var player: MediaPlayer? = null
    private val timeUp = Runnable { stop() }
    private val unlocked = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) = stop()
    }

    private val sound = AudioAttributes.Builder()
        .setUsage(AudioAttributes.USAGE_ALARM)
        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
        .build()

    init {
        // Trey died while it rang: the volume is still up.
        restore()
    }

    fun start() {
        if (ringing) return
        ringing = true
        // Written down first, so a death in between cannot leave it loud.
        saved.edit().putInt(VOLUME, audio.getStreamVolume(AudioManager.STREAM_ALARM)).commit()
        runCatching { audio.setStreamVolume(AudioManager.STREAM_ALARM, audio.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0) }
        player = play(RingtoneManager.TYPE_ALARM) ?: play(RingtoneManager.TYPE_RINGTONE)
        @Suppress("DEPRECATION")
        runCatching { vibrator.vibrate(VibrationEffect.createWaveform(longArrayOf(0, 600, 400), 0), sound) }
        context.registerReceiver(unlocked, IntentFilter(Intent.ACTION_USER_PRESENT))
        main.postDelayed(timeUp, 60_000)
        notice()
        changed(true)
    }

    fun stop() {
        if (!ringing) return
        ringing = false
        main.removeCallbacks(timeUp)
        context.unregisterReceiver(unlocked)
        player?.release()
        player = null
        vibrator.cancel()
        restore()
        manager.cancel(ID)
        changed(false)
    }

    private fun play(type: Int): MediaPlayer? {
        // Android keeps a copy of these for everyone. The owner's own sound file may not be Trey's to read.
        val uri = RingtoneManager.getDefaultUri(type)
        val player = MediaPlayer()
        return runCatching {
            player.setAudioAttributes(sound)
            player.setDataSource(context, uri)
            player.isLooping = true
            // Keeps the CPU awake, so the 60 s end on time.
            player.setWakeMode(context, PowerManager.PARTIAL_WAKE_LOCK)
            player.prepare()
            player.start()
            player
        }.getOrElse {
            player.release()
            null
        }
    }

    private fun restore() {
        val volume = saved.getInt(VOLUME, -1)
        if (volume < 0) return
        runCatching { audio.setStreamVolume(AudioManager.STREAM_ALARM, volume, 0) }
        saved.edit().remove(VOLUME).commit()
    }

    private fun notice() {
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL, "Ringing", NotificationManager.IMPORTANCE_HIGH).apply {
                setSound(null, null)
                enableVibration(false)
            },
        )
        val stop = PendingIntent.getForegroundService(
            context, 3, Intent(context, LinkService::class.java).setAction(LinkService.STOP_RINGING),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val note = Notification.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_mark)
            .setContentTitle("Your laptop is looking for this phone")
            .setCategory(Notification.CATEGORY_ALARM)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
            .build()
        manager.notify(ID, note)
    }
}
