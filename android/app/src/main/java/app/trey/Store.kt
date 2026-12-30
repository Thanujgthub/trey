package app.trey

import android.content.Context
import android.os.SystemClock
import android.util.AtomicFile
import app.trey.core.Peer
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlin.math.abs

private const val MAX_FINISHED = 500
private const val MAX_CANCELS = 100

/** Everything Trey remembers. Thread safe. */
class Store(context: Context) {
    private val file = AtomicFile(File(context.filesDir, "state.json"))

    // One line for each finished id: adding one stays quick, however long the list of items is.
    private val log = File(context.filesDir, "finished")
    private val writer = Executors.newSingleThreadScheduledExecutor()
    private val writing = Any()
    private var queued = false
    private var delay = 300L

    private var savedPeer: Peer? = null
    private var savedPrefs = Prefs()
    private var hidden = false
    private var quiet = 0L

    // The file is there and would not be read: it is left alone rather than written over.
    private var unreadable = false
    data class Partial(val uri: String, val mtime: Long?, val size: Long?)

    private val partials = HashMap<String, Partial>()
    private val done = LinkedHashMap<String, String>()
    private val cancels = LinkedHashSet<String>()

    /** Gives the list to save. What was on disk until somebody else sets it. */
    @Volatile
    var items: () -> JSONArray = { JSONArray() }

    init {
        read()
        readLog()
    }

    private fun read() {
        val bak = File(file.baseFile.path + ".bak")
        if (!file.baseFile.exists() && !bak.exists()) {
            File(file.baseFile.path + ".new").delete()
            return
        }
        var text: String? = null
        for (attempt in 1..5) {
            try {
                text = String(file.readFully(), Charsets.UTF_8)
                break
            } catch (_: IOException) {
                Thread.sleep(100)
            }
        }
        // shortcut: nothing is saved until the next start then; read again before each write if this is ever seen.
        if (text == null) {
            unreadable = true
            return
        }
        try {
            val json = JSONObject(text)
            json.optJSONObject("peer")?.let { savedPeer = Peer(it.getString("pin"), it.getString("name")) }
            val default = Prefs()
            val sideAt = json.optDouble("sideAt", default.sideAt.toDouble()).toFloat().takeIf { it.isFinite() }?.coerceIn(0f, 1f) ?: default.sideAt
            // Up to 1.4.0 the bar began at 40%, right where the thumb swipes Back. One the owner moved stays.
            val moveUp = json.optInt("barSchema", 1) < 2 && abs(sideAt - 0.4f) < 0.005f
            savedPrefs = Prefs(
                json.optBoolean("clipboard", true), json.optBoolean("shots", true),
                json.optBoolean("copy", true), json.optBoolean("codes", true), json.optBoolean("bar", true),
                if (json.optString("side") == "right") Side.Right else Side.Left,
                if (moveUp) default.sideAt else sideAt,
                SideSize.entries.firstOrNull { it.name.equals(json.optString("size"), true) } ?: default.sideSize,
                json.optBoolean("swipeOpen"), json.optBoolean("autoOpenLinks"), json.optBoolean("savePictures"),
                json.optDouble("panelAt").toFloat().takeIf { it.isFinite() }?.coerceIn(0f, 1f),
                json.optBoolean("doubleTapOpen"), json.optBoolean("autoHideSide"),
            )
            hidden = json.optBoolean("hidden")
            quiet = json.optLong("quietUntil")
            json.optJSONArray("items")?.let { saved -> items = { saved } }
            json.optJSONObject("partials")?.let { saved ->
                for (id in saved.keys()) {
                    val partial = when (val row = saved.opt(id)) {
                        is String -> Partial(row, null, null)
                        is JSONObject -> row.optString("uri").takeIf { it.isNotEmpty() }?.let {
                            Partial(it, row.optLong("mtime", -1L).takeIf { time -> time >= 0 }, row.optLong("size", -1L).takeIf { size -> size >= 0 })
                        }
                        else -> null
                    }
                    if (partial != null) partials[id] = partial
                }
            }
            json.optJSONArray("cancels")?.let { a -> for (i in 0 until a.length()) cancels.add(a.getString(i)) }
        } catch (e: JSONException) {
            // Set aside, start clean.
            file.baseFile.renameTo(File(file.baseFile.path + ".broken"))
            savedPeer = null
            savedPrefs = Prefs()
            hidden = false
            quiet = 0
            items = { JSONArray() }
            partials.clear()
            cancels.clear()
        }
    }

    private fun readLog() {
        val text = runCatching { log.readText() }.getOrNull() ?: return
        val lines = text.lines().filter { it.isNotEmpty() }
        for (line in lines.takeLast(MAX_FINISHED)) runCatching { JSONArray(line).let { done[it.getString(0)] = it.getString(1) } }
        // Killed before state.json said so: these are whole, not parts to be thrown away.
        partials.keys.removeAll(done.keys)
        if (lines.size < 2 * MAX_FINISHED && text.endsWith('\n')) return
        val short = AtomicFile(log)
        runCatching {
            val out = short.startWrite()
            done.forEach { (id, where) -> out.write(line(id, where)) }
            short.finishWrite(out)
        }
    }

    private fun line(id: String, where: String) = (JSONArray().put(id).put(where).toString() + "\n").toByteArray()

    var peer: Peer?
        @Synchronized get() = savedPeer
        /** On disk before it returns. */
        set(value) {
            synchronized(this) { savedPeer = value }
            write()
        }

    var prefs: Prefs
        @Synchronized get() = savedPrefs
        set(value) {
            synchronized(this) { savedPrefs = value }
            changed()
        }

    /** The bar at the edge, hidden by the owner. */
    var sideHidden: Boolean
        @Synchronized get() = hidden
        set(value) {
            synchronized(this) { hidden = value }
            changed()
        }

    var quietUntil: Long
        @Synchronized get() = quiet
        set(value) {
            synchronized(this) { quiet = value }
            changed()
        }

    @Synchronized
    fun partial(id: String): Partial? = partials[id]

    fun partial(id: String, partial: Partial?) {
        synchronized(this) { if (partial == null) partials.remove(id) else partials[id] = partial }
        changed()
    }

    @Synchronized
    fun partialIds(): List<String> = partials.keys.toList()

    @Synchronized
    fun finished(id: String): String? = done[id]

    /** Outlives Trey being killed right after. */
    fun finish(id: String, where: String) {
        synchronized(this) {
            done[id] = where
            while (done.size > MAX_FINISHED) done.remove(done.keys.first())
            partials.remove(id)
        }
        synchronized(log) {
            try {
                FileOutputStream(log, true).use { it.write(line(id, where)) }
            } catch (_: IOException) {
                // A full disk: known until Trey is killed, which is long enough for the laptop to hear of it.
            }
        }
        changed()
    }

    /** Things and batches the owner stopped. Told again after every welcome: nobody knows whether the laptop heard it. */
    fun cancel(id: String) {
        synchronized(this) {
            cancels.add(id)
            while (cancels.size > MAX_CANCELS) cancels.remove(cancels.first())
        }
        changed()
    }

    @Synchronized
    fun cancelled(id: String, batch: String? = null) = id in cancels || batch in cancels

    @Synchronized
    fun cancels(): List<String> = cancels.toList()

    fun dropCancels() {
        synchronized(this) { cancels.clear() }
        changed()
    }

    /** Writes a little later, everything that changed meanwhile in one go. */
    @Synchronized
    fun changed() {
        if (queued) return
        queued = true
        writer.schedule({
            synchronized(this) { queued = false }
            write()
        }, delay, TimeUnit.MILLISECONDS)
    }

    /** At once, for what must outlive Trey being killed right after. */
    fun write(): Unit = synchronized(writing) {
        if (unreadable) return@synchronized
        val began = SystemClock.elapsedRealtime()
        val list = items()
        val json = synchronized(this) {
            JSONObject()
                .put("peer", savedPeer?.let { JSONObject().put("pin", it.pin).put("name", it.name) })
                .put("clipboard", savedPrefs.clipboardFromLaptop)
                .put("shots", savedPrefs.shotsOnLaptop)
                .put("copy", savedPrefs.clipboardToLaptop)
                .put("codes", savedPrefs.codesOnLaptop)
                .put("bar", savedPrefs.sideBar)
                .put("side", savedPrefs.side.name.lowercase())
                .put("sideAt", savedPrefs.sideAt.toDouble())
                .put("barSchema", 2)
                .put("panelAt", savedPrefs.panelAt?.toDouble())
                .put("size", savedPrefs.sideSize.name.lowercase())
                .put("swipeOpen", savedPrefs.swipeOpen)
                .put("autoOpenLinks", savedPrefs.autoOpenLinks)
                .put("savePictures", savedPrefs.saveLaptopPictures)
                .put("doubleTapOpen", savedPrefs.doubleTapOpen)
                .put("autoHideSide", savedPrefs.autoHideSide)
                .put("hidden", hidden)
                .put("quietUntil", quiet)
                .put("items", list)
                .put("partials", JSONObject().also { saved ->
                    partials.forEach { (id, partial) ->
                        saved.put(id, JSONObject().put("uri", partial.uri).put("mtime", partial.mtime).put("size", partial.size))
                    }
                })
                .put("cancels", JSONArray().also { a -> cancels.forEach { a.put(it) } })
        }
        var out: FileOutputStream? = null
        try {
            out = file.startWrite()
            out.write(json.toString().toByteArray())
            file.finishWrite(out)
        } catch (e: IOException) {
            out?.let(file::failWrite)
        }
        // Thousands of files make the list long: save it less often then.
        synchronized(this) { delay = ((SystemClock.elapsedRealtime() - began) * 20).coerceIn(300, 5000) }
    }
}
