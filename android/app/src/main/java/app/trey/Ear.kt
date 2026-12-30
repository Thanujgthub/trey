package app.trey

import android.Manifest
import android.app.Activity
import android.app.Application
import android.app.KeyguardManager
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.PixelFormat
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import android.webkit.MimeTypeMap
import android.widget.Toast
import app.trey.core.paymentApp
import app.trey.ui.isPrivate
import java.io.File
import java.io.IOException
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread
import app.trey.ui.sendClipboard as putOnBar

private const val MAX_PICTURE_FILE = 64L shl 20
private val RESUMED = Regex("""^\[\d+,([\w.]+)/""")

/**
 * Hears what is copied in other apps. Android refuses Trey's clipboard listener and says so in the system log;
 * then a window of one pixel takes the focus for a moment and may read it. All on the main thread.
 */
class Ear(private val context: Application, private val live: LiveBar) {
    private val main = Handler(Looper.getMainLooper())
    private val clipboard = context.getSystemService(ClipboardManager::class.java)
    private val windows = context.getSystemService(WindowManager::class.java)
    private val power = context.getSystemService(PowerManager::class.java)
    private val keyguard = context.getSystemService(KeyguardManager::class.java)
    private val worker = Executors.newSingleThreadExecutor()
    private val folder = File(context.cacheDir, "copied")

    private var reader: Process? = null
    private var died = false

    // Android let this reader see the whole log.
    private var allowed = false

    // This phone does not say when Trey is refused.
    private var late = false
    private var tested = false
    private var probing = false

    private var window: View? = null
    private var again = false
    private var say: ((String?) -> Unit)? = null

    // Clips older than this, or with the stamp just handled, are not news.
    private var since = 0L
    private var handled = 0L
    private var copies = 0

    // Our own setPrimaryClip writes the same line.
    private var own = 0L

    /** The app in front, as far as the log says. */
    var front: String? = null
        private set

    /** Every copy is heard, so what the clipboard holds is known. */
    val hears get() = reader != null && allowed && tested && !late

    private val heard = ClipboardManager.OnPrimaryClipChangedListener {
        // Trey, or its tiny window, has the focus.
        when {
            window != null -> again = true
            mayRead() -> runCatching { take(clip()) }
            SystemClock.elapsedRealtime() - own >= 400 -> live.held = null
        }
    }

    init {
        worker.execute { folder.deleteRecursively() }
    }

    private fun permitted() = context.checkSelfPermission(Manifest.permission.READ_LOGS) == PackageManager.PERMISSION_GRANTED

    // The bar at the edge needs it too: which app is in front is in the same log.
    private fun wanted() = permitted() && Settings.canDrawOverlays(context) &&
        (live.prefs.value.clipboardToLaptop || live.prefs.value.sideBar)

    fun copying(): Copying = when {
        !permitted() -> Copying.Cable
        reader != null && allowed -> if (late) Copying.Late else Copying.On
        // Below 13 there is no question: it starts by itself.
        Build.VERSION.SDK_INT < 33 && !died -> Copying.On
        else -> Copying.Ask
    }

    fun start() {
        died = false
        sync()
    }

    /** Ends the reader when it is not wanted. Starts it only where Android asks nothing. */
    fun sync() {
        if (!wanted()) stop() else if (Build.VERSION.SDK_INT < 33 && !died) listen()
    }

    /** Android asks its question only when an activity of Trey has the focus: then, or where it never asks. */
    fun listen() {
        if (reader != null || !wanted()) return
        val process = runCatching {
            ProcessBuilder("logcat", "-b", "system,events", "-T", "1", "-v", "raw", "ClipboardService:E", "wm_set_resumed_activity:I", "am_set_resumed_activity:I", "*:S")
                .redirectErrorStream(true).start()
        }.getOrNull() ?: return
        reader = process
        died = false
        allowed = Build.VERSION.SDK_INT < 33
        tested = false
        since = System.currentTimeMillis()
        clipboard.addPrimaryClipChangedListener(heard)
        thread(name = "trey-ear", isDaemon = true) {
            try {
                process.inputStream.bufferedReader().forEachLine { line -> main.post { read(process, line) } }
            } catch (_: IOException) {
                // destroy() interrupts the read.
            }
            main.post { ended(process) }
        }
        live.checkHealth()
    }

    /** The question's screen is gone. Refused or ignored, no line of another process ever comes. */
    fun asked() {
        val process = reader ?: return
        main.postDelayed({ if (reader === process && !allowed) stop() }, 3000)
    }

    fun stop() {
        val process = reader ?: return
        forget()
        process.destroy()
    }

    private fun ended(process: Process) {
        if (reader !== process) return
        died = true
        forget()
        process.destroy()
    }

    private fun forget() {
        reader = null
        allowed = false
        late = false
        probing = false
        front = null
        live.held = null
        clipboard.removePrimaryClipChangedListener(heard)
        live.away()
        live.checkHealth()
    }

    /** What was copied while the laptop was away stays here. */
    fun connected() {
        since = System.currentTimeMillis()
    }

    fun wrote() {
        own = SystemClock.elapsedRealtime()
    }

    private fun read(process: Process, line: String) {
        if (reader !== process) return
        val app = RESUMED.find(line)?.groupValues?.get(1)
        if (app != null) {
            val other = app != front
            // What was copied in a payment app stays there, also when Android tells of it only now.
            if (other && front?.let(::paymentApp) == true) since = System.currentTimeMillis()
            front = app
            live.away()
            if (!allowed) {
                allowed = true
                live.checkHealth()
            }
            if (!tested) {
                main.removeCallbacks(test)
                main.postDelayed(test, 500)
            } else if (late && other && app != context.packageName) {
                copied()
            }
            return
        }
        val refused = "Denying clipboard access to ${context.packageName}"
        val at = line.indexOf(refused)
        if (at < 0 || line.getOrNull(at + refused.length).let { it != null && (it == '.' || it == '_' || it.isLetterOrDigit()) }) return
        when {
            probing -> probing = false
            SystemClock.elapsedRealtime() - own < 400 -> {}
            else -> {
                if (late) {
                    late = false
                    live.checkHealth()
                }
                copied()
            }
        }
    }

    /** Asks for the clipboard without the focus: a phone that writes the line does it now. */
    private val test = Runnable {
        val process = reader
        if (process == null || tested || !allowed || live.inFront || front == context.packageName) return@Runnable
        if (!power.isInteractive || keyguard.isKeyguardLocked) return@Runnable
        tested = true
        probing = true
        runCatching { clipboard.hasPrimaryClip() }
        main.postDelayed({
            if (reader === process && probing) {
                probing = false
                late = true
                live.checkHealth()
            }
        }, 700)
    }

    // Counts the quiet times, so that what was read before one never leaves during or after it.
    private val quietGeneration = AtomicLong()

    // What was copied before this moment was copied while it was quiet.
    @Volatile private var quietEnd = live.quietUntil.value

    fun quietChanged(until: Long) {
        quietGeneration.incrementAndGet()
        quietEnd = if (until > 0) until else System.currentTimeMillis()
    }

    private fun mayRead() = !live.quiet && wanted() && live.prefs.value.clipboardToLaptop && live.link.value == LinkState.Connected && power.isInteractive &&
        !keyguard.isKeyguardLocked && front?.let(::paymentApp) != true

    private fun copied() {
        // One that may not be read can be anything.
        if (mayRead()) look() else live.held = null
    }

    /** Asked for by the owner: it goes on the bar like anything sent. */
    fun send(say: (String?) -> Unit) {
        if (!Settings.canDrawOverlays(context)) {
            runCatching {
                context.startActivity(
                    Intent().setClassName(context, ShareActivity.CLIPBOARD)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK),
                )
            }
            return say(null)
        }
        if (front?.let(::paymentApp) == true) return say("Could not read this")
        this.say = say
        look()
    }

    private fun look() {
        if (window != null) {
            again = true
            return
        }
        val view = object : View(context) {
            override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
                super.onWindowFocusChanged(hasWindowFocus)
                if (!hasWindowFocus || window !== this) return
                focused()
                close(this)
            }
        }
        val params = LayoutParams(
            1, 1, LayoutParams.TYPE_APPLICATION_OVERLAY,
            // ALT_FOCUSABLE_IM: the keyboard of the app under it stays open.
            LayoutParams.FLAG_NOT_TOUCH_MODAL or LayoutParams.FLAG_NOT_TOUCHABLE or
                LayoutParams.FLAG_ALT_FOCUSABLE_IM or LayoutParams.FLAG_LAYOUT_IN_SCREEN,
            PixelFormat.TRANSLUCENT,
        ).apply { gravity = Gravity.START or Gravity.TOP }
        window = view
        if (runCatching { windows.addView(view, params) }.isFailure) {
            window = null
            gaveUp()
            return
        }
        // Usually it has the focus at once. A busy phone takes its time, and until then the window is in nobody's way.
        main.postDelayed({
            if (window === view) {
                gaveUp()
                close(view)
            }
        }, 2500)
    }

    private fun close(view: View) {
        window = null
        // Not from inside its own callback.
        main.post { runCatching { windows.removeViewImmediate(view) } }
        if (!again && say == null) return
        again = false
        main.post { if (say != null || mayRead()) look() }
    }

    private fun gaveUp() {
        live.held = null
        val asked = say ?: return
        say = null
        asked("Could not read this")
    }

    private fun focused() {
        val asked = say
        say = null
        if (asked == null && !mayRead()) return
        runCatching {
            val clip = clip()
            if (asked == null) return@runCatching take(clip)
            handled = clip?.description?.timestamp ?: 0
            asked(putOnBar(context, live))
        }.onFailure { asked?.invoke("Could not read this") }
    }

    /** Reads it. Whatever was heard until now is in there. */
    private fun clip(): ClipData? {
        again = false
        return clipboard.primaryClip
    }

    /** What was just copied goes to the laptop's clipboard. */
    private fun take(clip: ClipData?) {
        if (!mayRead() || clip == null || clip.itemCount == 0) return
        // Also for Trey's own: a chip copied by hand takes the place of what the laptop put there.
        if (clip.getItemAt(0).text?.toString() != live.held) live.held = null
        val description = clip.description
        if (description.label?.toString() == "Trey") return
        val stamp = description.timestamp
        // Android looks for links in a long text and then tells of it once more, with the same stamp. It is read again
        // rather than guessed at, so that a real second copy right after the first is never lost.
        if (stamp != 0L && (stamp < maxOf(since, quietEnd) || stamp == handled)) return
        handled = stamp
        val number = ++copies
        val quiet = quietGeneration.get()
        val item = clip.getItemAt(0)
        val secret = clip.isPrivate()
        val uri = item.uri ?: return text(wordsOf(item), secret)
        // The app that has it answers when it likes, so not on this thread.
        worker.execute {
            val mime = if (clip.itemCount == 1) runCatching { context.contentResolver.getType(uri) }.getOrNull() else null
            if (mime?.startsWith("image/") == true) {
                if (!secret) picture(uri, mime, number, quiet)
            } else {
                val words = wordsOf(item)
                main.post { if (number == copies && quiet == quietGeneration.get() && mayRead()) text(words, secret) }
            }
        }
    }

    private fun wordsOf(item: ClipData.Item): String? = item.text?.toString()
        ?: if (item.htmlText != null || item.intent != null) runCatching { item.coerceToText(context)?.toString() }.getOrNull() else null

    private fun text(text: String?, secret: Boolean) {
        if (mayRead() && !text.isNullOrEmpty() && text.length <= MAX_TEXT) live.copy(text, secret)
    }

    private fun picture(uri: Uri, mime: String, number: Int, quiet: Long) {
        // Only other apps' content: never files of our own, never paths.
        if (uri.scheme != "content" || uri.authority?.substringAfter('@')?.startsWith(context.packageName) != false) return
        val input = runCatching { context.contentResolver.openInputStream(uri) }.getOrNull() ?: return
        val extension = MimeTypeMap.getSingleton().getExtensionFromMimeType(mime) ?: "img"
        val file = File(folder, "${UUID.randomUUID()}.$extension")
        val whole = runCatching {
            folder.mkdirs()
            input.use { from ->
                file.outputStream().use { to ->
                    val buffer = ByteArray(1 shl 18)
                    var total = 0L
                    while (true) {
                        if (quiet != quietGeneration.get() || live.quiet) throw IOException("quiet")
                        val count = from.read(buffer)
                        if (count < 0) break
                        total += count
                        if (total > MAX_PICTURE_FILE) throw IOException("too big")
                        to.write(buffer, 0, count)
                    }
                }
            }
        }.isSuccess
        if (!whole) {
            file.delete()
            return
        }
        val thumb = runCatching { live.thumbOfFile(file, mime) }.getOrNull()
        // Something newer was copied while this one was read.
        main.post {
            if (number == copies && quiet == quietGeneration.get() && mayRead()) {
                live.copyPicture(file, "picture.$extension", mime, thumb)
            } else file.delete()
        }
    }
}

/**
 * A screen nobody sees: it has the focus while Android asks whether Trey may read the device log.
 * With [SEND] it reads the clipboard itself: started from the notification, it also closes the shade a window would lie under.
 * With [OPEN_PANEL] it opens the bar at the edge and is gone.
 */
class AskActivity : Activity() {
    companion object {
        const val SEND = "app.trey.SEND"
        const val OPEN_PANEL = "app.trey.OPEN_PANEL"
    }

    private val main = Handler(Looper.getMainLooper())
    private val live get() = (application as TreyApp).live
    private var started = false
    private var left = false
    private val noQuestion = Runnable {
        // Refused a moment ago: Android then keeps quiet for a minute.
        if (live.ear.copying() == Copying.Ask) tell("Android asks again in a minute")
        finish()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState != null) finish() else openedPanel(intent)
    }

    private fun openedPanel(intent: Intent?): Boolean {
        if (intent?.action != OPEN_PANEL) return false
        if (live.peer() != null && Settings.canDrawOverlays(this)) {
            live.startLink()
            live.hideSide(false)
            if (live.quiet) live.setQuiet(0)
            live.openSidePanel()
        } else {
            // Trey's own screen asks for the laptop and the permission.
            startActivity(Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }
        finish()
        return true
    }

    override fun onStop() {
        super.onStop()
        left = true
    }

    /** Left with Home in front of the question, which Android takes for a no: the next tap finds this one again. */
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (openedPanel(intent) || !left) return
        left = false
        started = false
        live.ear.stop()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus) {
            main.removeCallbacks(noQuestion)
        } else if (started) {
            finish()
        } else if (!isFinishing) {
            started = true
            if (intent.action == SEND) {
                runCatching { putOnBar(this, live) }.getOrDefault("Could not read this")?.let(::tell)
                finish()
            } else {
                live.ear.listen()
                main.postDelayed(noQuestion, 2500)
            }
        }
    }

    private fun tell(line: String) = Toast.makeText(applicationContext, line, Toast.LENGTH_SHORT).show()

    override fun onDestroy() {
        main.removeCallbacks(noQuestion)
        // The one that only opened the bar asked nothing: a question another one is showing goes on.
        if (intent?.action != OPEN_PANEL) live.ear.asked()
        super.onDestroy()
    }
}
