package app.trey

import android.Manifest
import android.app.AppOpsManager
import android.app.Application
import android.app.KeyguardManager
import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PersistableBundle
import android.os.PowerManager
import android.os.SystemClock
import android.provider.MediaStore
import android.provider.Settings
import android.util.Log
import androidx.core.content.ContextCompat
import app.trey.core.Batch
import app.trey.core.LaptopStatus
import app.trey.core.Offer
import app.trey.core.Opened
import app.trey.core.OutText
import app.trey.core.PairState
import app.trey.core.Peer
import app.trey.core.PhoneHost
import app.trey.core.PhoneServer
import app.trey.core.PhoneStatus
import app.trey.core.Put
import app.trey.core.Receive
import app.trey.core.ShotInfo
import app.trey.core.isValidWebUrl
import app.trey.core.paymentApp
import app.trey.core.shouldWriteFromLaptop
import app.trey.ui.SENSITIVE
import app.trey.ui.day
import app.trey.ui.start
import app.trey.ui.thing
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.net.Inet4Address
import java.net.NetworkInterface
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

// The newest thing is always kept, however many files it is.
private const val THINGS_KEPT = 60
private const val FILES_KEPT = 3000

// The laptop makes its own picture once the file is there.
private const val THUMBS_PER_BATCH = 60
private const val OUTBOX_LIMIT = 300L shl 20
const val MAX_TEXT = 1_000_000
private val MOBILE_PREFIXES = listOf("rmnet", "ccmni", "v4-", "clat", "dummy")
private const val PINS = 4
private const val CLIPS = 5
private const val PASTED_KEPT = 4
private const val CODE_KEPT = 60_000L

// docs/PROTOCOL.md: an inbox note is at most 16 KiB of UTF-8.
private const val MAX_NOTE = 16 * 1024

internal fun noteBody(text: String) = cut(text, MAX_NOTE)

/** What the laptop asks for that is no thing on the bar: a photo, or a scan of a page. */
data class CaptureAsk(val scan: Boolean, val at: Long)

private class Code(val key: String, val code: String, val from: String, val app: String, val at: Long)

/** Bytes a second of one thing, however many files and pipes it is. */
private class Pace {
    private var since = 0L
    private var last = 0L
    private var bytes = 0L
    private var speed = 0L

    fun add(count: Long): Long {
        val now = SystemClock.elapsedRealtime()
        if (now - last > 1000) {
            // It stood still: start over.
            since = now
            bytes = 0
            speed = 0
        } else {
            bytes += count
        }
        last = now
        if (now - since >= 500) {
            speed = bytes * 1000 / (now - since)
            since = now
            bytes = 0
        }
        return speed
    }
}

/** A bar item with what is needed to finish it. */
private class Rec(
    var item: BarItem,
    var copy: File? = null,
    var persisted: Boolean = false,
    val mtime: Long = 0,
    val batch: Batch? = null,
    /** A text for the laptop's bar only, not for its clipboard. */
    val note: Boolean = false,
    /** A photo or scan just made, for the laptop's clipboard. */
    val capture: Boolean = false,
) {
    var pace = Pace()

    val over get() = item.state == ItemState.Done || item.state == ItemState.Failed
}

private fun newId(prefix: String) = "$prefix-${UUID.randomUUID()}"

private fun kindOf(mime: String) = when (mime.substringBefore('/')) {
    "image" -> Kind.Photo
    "video" -> Kind.Video
    "audio" -> Kind.Audio
    else -> Kind.File
}

private fun cut(text: String, bytes: Int): String {
    var short = text.take(bytes)
    while (short.toByteArray().size > bytes) short = short.dropLast(maxOf(1, (short.toByteArray().size - bytes) / 3))
    return if (short.lastOrNull()?.isHighSurrogate() == true) short.dropLast(1) else short
}

private fun isLink(text: String): Boolean {
    val t = text.trim()
    if (t.any { it.isWhitespace() }) return false
    val uri = Uri.parse(t)
    return uri.scheme?.lowercase() in listOf("http", "https") && !uri.host.isNullOrEmpty()
}

/** The heart: what the screens call on one side, what core asks of the phone on the other. */
class LiveBar(private val context: Application) : TreyBar, PhoneHost, Arrival {
    private val store = Store(context)
    private val outbox = Outbox(context)
    private val inbox = Inbox(context, store, this)
    private val notices = Notices(context)
    private val main = Handler(Looper.getMainLooper())
    private val work = Executors.newSingleThreadExecutor()
    private val copier = Executors.newSingleThreadExecutor()

    // On its own: a big shared file must not hold up a camera-roll photo or capture.
    private val photos = Executors.newSingleThreadExecutor()

    // On its own: a big folder must not hold up a photo.
    private val packer = Executors.newSingleThreadExecutor()
    private val zips = File(context.cacheDir, "folder-zips")
    private var packs = 0
    private val control = Executors.newSingleThreadScheduledExecutor()

    // The laptop knows this phone by its key: with a new one the old pairing is dead.
    private val server by lazy { PhoneServer(this, Keys.identity { if (store.peer != null) forgetPeer() }) }

    private val power = context.getSystemService(PowerManager::class.java)
    private val keyguard = context.getSystemService(KeyguardManager::class.java)
    private val wifi = context.getSystemService(WifiManager::class.java)
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    private val wake = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "trey:transfer").apply { setReferenceCounted(false) }

    @Suppress("DEPRECATION")
    private val fast = wifi.createWifiLock(
        if (Build.VERSION.SDK_INT >= 34) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF,
        "trey:transfer",
    ).apply { setReferenceCounted(false) }
    private val multicast = wifi.createMulticastLock("trey:pairing").apply { setReferenceCounted(false) }

    /** What the laptop put on this clipboard, as far as Trey knows it is still there. Main thread. */
    var held: String? = null

    // One count for texts and pictures from the laptop: a picture that took long never lands on something newer.
    private val clipSeq = AtomicLong()

    /** True while MainActivity is in front: what arrives then needs no notification, what arrived before no longer. */
    @Volatile var front = false
        set(value) {
            field = value
            if (value) work.execute(notices::clear)
        }

    @Volatile private var pairingOpen = false
    @Volatile private var battery: Int? = null
    @Volatile private var charging = false

    private val lock = Any()
    private val recs = ArrayList<Rec>()
    private val changed = Channel<Unit>(Channel.CONFLATED)
    private val thumbs = ConcurrentHashMap<String, ByteArray>()

    override val link = MutableStateFlow(if (store.peer == null) LinkState.Unpaired else LinkState.Searching)
    override val laptop = MutableStateFlow(store.peer?.name)
    override val items = MutableStateFlow(emptyList<BarItem>())
    override val shots = MutableStateFlow(emptyList<Shot>())
    override val photoAccess = MutableStateFlow(PhotoAccess.None)
    override val pairing = MutableStateFlow<Pairing>(Pairing.Closed)
    override val prefs = MutableStateFlow(store.prefs)
    override val health = MutableStateFlow(Health(mayRunInBackground = true, notificationsAllowed = true))
    override val addresses = MutableStateFlow(emptyList<String>())
    override val sideAway = MutableStateFlow(false)
    override val copied = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    override val ringing = MutableStateFlow(false)
    override val recentClips = MutableStateFlow(emptyList<ClipItem>())
    override val quietUntil = MutableStateFlow(store.quietUntil)
    override val laptopInfo = MutableStateFlow(LaptopInfo())
    val captureAsk = MutableStateFlow<CaptureAsk?>(null)

    /** The owner wants the bar open, since then (uptime). Kept until the bar took it: its service may only be starting. */
    val openAsk = MutableSharedFlow<Long>(replay = 1)

    val quiet get() = quietUntil.value > System.currentTimeMillis()

    // A code that came while the laptop was not there, for a minute, in memory only.
    @Volatile private var lateCode: Code? = null

    /** What this phone can do beyond version 1.2, docs/PROTOCOL.md section 5. */
    private val features by lazy {
        listOfNotNull(
            "link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state".takeIf { hasNoteListener(context) }, "media-lock", "transfer-sha256",
        )
    }

    /** Hidden by the owner until shown again. */
    val sideHidden = MutableStateFlow(store.sideHidden)
    val ear = Ear(context, this)
    private val ringer = Ringer(context) { on ->
        ringing.value = on
        if (!on) server { ring(false) }
    }

    // Trey's own screens that are in front. Main thread.
    private var screens = 0
    val inFront get() = screens > 0

    // Codes sent lately, by notification. Only on the control thread; never written anywhere.
    private val codes = HashMap<String, Long>()

    private val roll = Roll(context) { all, added, gone -> rollChanged(all, added, gone) }

    // Items

    private fun restore() {
        val saved = store.items()
        for (i in 0 until saved.length()) {
            runCatching { recs.add(recOf(saved.getJSONObject(i))) }
        }
        store.items = {
            trim()
            JSONArray(synchronized(lock) { recs.map(::json) })
        }
        items.value = recs.map { it.item }
        // The list may be thousands long and change a hundred times a second.
        CoroutineScope(Dispatchers.Default).launch {
            for (change in changed) {
                items.value = synchronized(lock) { recs.map { it.item } }
                delay(50)
            }
        }
        // Nobody asks for these again.
        store.partialIds().filter { id -> recs.none { it.item.id == id && !it.over } }.forEach(inbox::drop)
        val keep = recs.mapNotNullTo(HashSet()) { it.copy }
        copier.execute { outbox.sweep(keep) }
        // Left by a death while a folder was packed.
        outbox.releaseTrees()
        packer.execute { zips.deleteRecursively() }
    }

    private fun recOf(json: JSONObject): Rec {
        fun text(key: String) = if (json.has(key)) json.getString(key) else null
        val direction = Direction.valueOf(json.getString("direction"))
        var state = ItemState.valueOf(json.getString("state"))
        var why = text("why")
        if (state == ItemState.Moving) state = ItemState.Waiting
        // Trey died while it read what was shared, and now that is out of reach.
        if (state == ItemState.Waiting && direction == Direction.ToLaptop && !json.has("uri") && !json.has("text")) {
            state = ItemState.Failed
            why = "unreadable"
        }
        val item = BarItem(
            id = json.getString("id"),
            direction = direction,
            kind = Kind.valueOf(json.getString("kind")),
            name = json.getString("name"),
            at = json.getLong("at"),
            state = state,
            size = json.optLong("size"),
            done = if (state == ItemState.Done) json.optLong("size") else 0,
            why = why,
            uri = text("uri")?.let(Uri::parse),
            mime = text("mime"),
            text = text("text"),
            batch = text("batch"),
            of = json.optInt("of", 1),
            pinned = json.optBoolean("pinned"),
        )
        val batch = item.batch?.let { Batch(it, json.optInt("n"), item.of) }
        return Rec(
            item, text("copy")?.let(::File), json.optBoolean("persisted"), json.optLong("mtime"), batch,
            json.optBoolean("note"), json.optBoolean("capture"),
        )
    }

    private fun json(rec: Rec): JSONObject = rec.item.let { item ->
        JSONObject()
            .put("id", item.id).put("direction", item.direction.name).put("kind", item.kind.name)
            .put("name", item.name).put("at", item.at).put("state", item.state.name).put("size", item.size)
            .put("why", item.why).put("uri", item.uri?.toString()).put("mime", item.mime).put("text", item.text)
            .put("batch", item.batch).put("n", rec.batch?.n).put("of", item.of)
            .put("copy", rec.copy?.path).put("persisted", rec.persisted).put("mtime", rec.mtime)
            .put("pinned", item.pinned).put("note", rec.note).put("capture", rec.capture)
    }

    private fun <T> edit(save: Boolean = true, block: () -> T): T {
        val result = synchronized(lock, block)
        changed.trySend(Unit)
        if (save) store.changed()
        return result
    }

    private fun find(id: String) = synchronized(lock) { recs.firstOrNull { it.item.id == id } }

    /** Drops the oldest things, whole ones only. Thousands of files push out other big batches, not single photos. */
    private fun trim() {
        var files = 0
        val extra = synchronized(lock) {
            recs.groupBy { it.item.thing }.values.filter { set -> set.all { it.over && !it.item.pinned } }.drop(1).filterIndexed { i, set ->
                val keep = i < THINGS_KEPT - 1 && files + set.size <= FILES_KEPT
                if (keep) files += set.size
                !keep
            }.flatten().also { recs.removeAll(it.toSet()) }
        }
        if (extra.isEmpty()) return
        extra.forEach(::discard)
        changed.trySend(Unit)
    }

    /** Frees what a removed item held. Call after it left the list. */
    private fun discard(rec: Rec) {
        thumbs.remove(rec.item.id)
        rec.copy?.let(outbox::delete)
        rec.item.uri?.takeIf { rec.persisted }?.let(::release)
    }

    /** Unless another item still needs it. */
    private fun release(uri: Uri) {
        if (synchronized(lock) { recs.none { it.item.uri == uri } }) outbox.release(uri)
    }

    private fun add(rec: Rec) = edit {
        // The same thing again, with more of it: it stays pinned.
        if (recs.any { it.item.id == rec.item.id && it.item.pinned }) rec.item = rec.item.copy(pinned = true)
        recs.removeAll { it.item.id == rec.item.id }
        rec.item.batch?.let { batch -> recs.firstOrNull { it.item.batch == batch }?.let { rec.pace = it.pace } }
        recs.add(0, rec)
    }

    private fun server(block: PhoneServer.() -> Unit) {
        control.execute { runCatching { server.block() }.onFailure { log("server: ${it.javaClass.simpleName}") } }
    }

    // Sending

    override fun send(shots: List<Shot>) {
        photos.execute {
            val batch = if (shots.size > 1) newId("b") else null
            for ((i, shot) in shots.withIndex()) {
                if (batch != null && store.cancelled(batch)) break
                val taken = Taken(shot.uri, shot.name, shot.mime, shot.size, shot.taken)
                offer(newId("s"), taken, batch?.let { Batch(it, i + 1, shots.size) })
            }
        }
    }

    override fun send(uris: List<Uri>, mime: String?, taken: () -> Unit) = share(uris, mime, { _, _ -> }) { taken() }

    override fun sendFolder(treeUri: Uri, taken: () -> Unit) {
        packFolder(treeUri) { taken() }
    }

    /** Starts local packing and returns the cancellable bar item id. */
    fun packFolder(treeUri: Uri, done: (List<String>) -> Unit): String {
        val id = newId("s")
        val mime = FolderZip.MIME
        val pending = Taken(null, "Folder.zip", mime, 0, 0)
        // Otherwise the permission ends with the screen that got it.
        synchronized(zips) {
            packs++
            outbox.holdTree(treeUri)
        }
        add(recOf(id, pending, null))
        packer.execute {
            var file: File? = null
            var finished = false
            try {
                if (store.cancelled(id) || peer() == null) return@execute
                zips.mkdirs()
                val zip = File.createTempFile("folder-", ".zip", zips).also { file = it }
                val name = FolderZip(context.contentResolver, treeUri, zip) {
                    if (store.cancelled(id) || peer() == null) throw IOException("cancelled")
                    touch()
                }.write()
                val ready = outbox.adopt(id, zip, name, mime)
                synchronized(lock) {
                    if (store.cancelled(id) || peer() == null || recs.none { it.item.id == id }) {
                        ready.copy?.let(outbox::delete)
                    } else {
                        offer(id, ready, null)
                        finished = true
                    }
                }
            } catch (e: Exception) {
                val why = (e as? FolderZipFailure)?.why ?: "unreadable"
                edit {
                    recs.firstOrNull { it.item.id == id }?.let {
                        it.item = it.item.copy(state = ItemState.Failed, why = why)
                        finished = true
                    }
                }
            } finally {
                file?.delete()
                // The same folder may be waiting once more.
                synchronized(zips) { if (--packs == 0) outbox.releaseTrees() }
                main.post { done(if (finished) listOf(id) else emptyList()) }
            }
        }
        return id
    }

    /**
     * [reading] gets the first name and, when it takes a while, how many percent are read.
     * [done] gets the new item ids once every uri is taken over.
     */
    fun share(uris: List<Uri>, mime: String?, reading: (String, Int) -> Unit, done: (List<String>) -> Unit) {
        copier.execute {
            val ids = ArrayList<String>()
            // [done] runs whatever happens: whoever waits for it must not wait for ever.
            try {
                takeOver(uris, mime, reading, ids)
            } catch (e: Throwable) {
                log("share: ${e.javaClass.simpleName}")
            } finally {
                main.post { done(ids) }
            }
        }
    }

    private fun takeOver(uris: List<Uri>, mime: String?, reading: (String, Int) -> Unit, ids: MutableList<String>) {
        val allPhotos = roll.access() == PhotoAccess.All
        var room = outbox.room()
        // All of them first: an open stream outlives the permission.
        val held = uris.mapNotNull { uri ->
            runCatching { outbox.hold(uri, mime, allPhotos, room > 0) }.getOrNull()
                ?.also { if (it.direct?.persisted == true) room-- }
        }
        val batch = if (held.size > 1) newId("b") else null
        val began = SystemClock.elapsedRealtime()
        var told = 0
        held.firstOrNull()?.let { main.post { reading(it.name, 0) } }
        held.forEachIndexed { i, pending ->
            val id = newId("s")
            val place = batch?.let { Batch(it, i + 1, held.size) }
            fun stopped() = store.cancelled(id, batch)
            // On the bar while it is read, so it can be cancelled.
            if (pending.direct == null) add(recOf(id, Taken(null, pending.name, pending.mime, maxOf(pending.size, 0), 0), place))
            val taken = outbox.take(id, pending) { read ->
                touch()
                if (stopped()) throw IOException("cancelled")
                val part = if (pending.size > 0) (read.toFloat() / pending.size).coerceAtMost(1f) else 0f
                val percent = ((i + part) * 100 / held.size).toInt()
                if (percent > told && SystemClock.elapsedRealtime() - began > 500) {
                    told = percent
                    main.post { reading(held[0].name, percent) }
                }
            }
            if (stopped()) {
                taken.copy?.let(outbox::delete)
                if (taken.persisted) release(pending.uri)
                return@forEachIndexed
            }
            offer(id, taken, place)
            ids.add(id)
        }
        store.write()
    }

    private fun recOf(id: String, taken: Taken, batch: Batch?, capture: Boolean = false): Rec {
        val item = BarItem(
            id, Direction.ToLaptop, kindOf(taken.mime), taken.name, System.currentTimeMillis(),
            if (taken.why == null) ItemState.Waiting else ItemState.Failed,
            size = taken.size, why = taken.why, uri = taken.uri, mime = taken.mime, batch = batch?.id, of = batch?.of ?: 1,
        )
        return Rec(item, taken.copy, taken.persisted, taken.mtime, batch, capture = capture)
    }

    private fun offer(id: String, taken: Taken, batch: Batch?, capture: Boolean = false) {
        val rec = recOf(id, taken, batch, capture)
        add(rec)
        if (taken.why == null) {
            val offer = offerOf(rec)
            server { if (wanted(rec)) offer(offer) }
        }
    }

    /** Not cancelled, delivered or failed while its thumbnail was made. */
    private fun wanted(rec: Rec) = synchronized(lock) { !rec.over && rec in recs }

    private fun offerOf(rec: Rec): Offer {
        val item = rec.item
        val thumb = if ((rec.batch?.n ?: 1) > THUMBS_PER_BATCH) null else thumbs[item.id]
            ?: outbox.thumb(item.uri, rec.copy, item.mime.orEmpty())?.also { thumbs[item.id] = it }
        return Offer(
            item.id, item.name, item.mime ?: "application/octet-stream", item.size, rec.mtime, thumb, rec.batch,
            how = if (rec.capture) "capture" else null,
            // One that waited long would take the place of what was copied there since.
            paste = rec.capture && System.currentTimeMillis() - item.at < 60_000,
        )
    }

    /** A photo or scan just made, for the laptop's clipboard. [file] moves into the outbox. */
    fun sendCapture(file: File, name: String, mime: String) {
        photos.execute {
            val id = newId("s")
            offer(id, outbox.adopt(id, file, name, mime), null, capture = true)
        }
    }

    override fun sendText(text: String) {
        shareText(text)
    }

    fun shareText(text: String): String {
        val id = newId("t")
        val body = text.take(MAX_TEXT)
        add(Rec(textItem(id, body, Direction.ToLaptop, ItemState.Waiting)))
        remember(body, fromLaptop = false)
        server { text(OutText(id, body)) }
        return id
    }

    /** How the laptop takes the note [id], or null. One that is there and too old for notes will not learn it by waiting. */
    private fun noteHow(id: String): String? {
        val up = link.value == LinkState.Connected
        if ("text-inbox" in laptopInfo.value.features) return "inbox"
        // Asked twice: the features come before the link and go after it.
        if (up && link.value == LinkState.Connected) fail(id, "old")
        return null
    }

    override fun sendNote(text: String) {
        val id = newId("t")
        val body = noteBody(text)
        if (body.isBlank() || peer() == null) return
        val rec = Rec(textItem(id, body, Direction.ToLaptop, ItemState.Waiting), note = true)
        add(rec)
        server { if (wanted(rec)) noteHow(id)?.let { text(OutText(id, body, it)) } }
    }

    private fun remember(text: String, fromLaptop: Boolean) {
        // Nothing gathers while the screen is off, locked or quiet: it was emptied then.
        if (text.isBlank() || quiet || !power.isInteractive || keyguard.isKeyguardLocked) return
        val clip = ClipItem(newId("k"), text, isLink(text), fromLaptop, System.currentTimeMillis())
        recentClips.update { old -> (listOf(clip) + old.filter { it.text != text }).take(CLIPS) }
    }

    override fun openLinkOnLaptop(url: String): Boolean {
        val link = url.trim()
        if (!has("link-open") || !isValidWebUrl(link)) return false
        server { openLink(link) }
        return true
    }

    private fun has(feature: String) = link.value == LinkState.Connected && feature in laptopInfo.value.features

    override fun laptopCommand(cmd: String) {
        if (has("media-lock") && laptopInfo.value.canControl) server { laptopCmd(cmd) }
    }

    /** A call rings here, continues, or stopped. Never kept. */
    fun call(on: Boolean, from: String, app: String, active: Boolean = on) {
        if (has("call-state")) server { this.call(on, from, app, active) }
    }

    override fun pin(id: String, pinned: Boolean) {
        edit {
            val these = recs.filter { it.item.id == id || it.item.batch == id }
            if (pinned && recs.filter { it.item.pinned }.distinctBy { it.item.thing }.size >= PINS) return@edit
            these.forEach { it.item = it.item.copy(pinned = pinned) }
        }
    }

    override fun setQuiet(durationMs: Long) {
        val ms = durationMs.coerceIn(0, 24 * 3_600_000L)
        val until = if (ms > 0) System.currentTimeMillis() + ms else 0
        ear.quietChanged(until)
        quietUntil.value = until
        store.quietUntil = until
        if (ms > 0) recentClips.value = emptyList()
        main.post {
            main.removeCallbacks(quietOver)
            if (ms > 0) main.postDelayed(quietOver, ms)
            away()
        }
        server { statusChanged() }
    }

    private val quietOver = Runnable { expireQuiet() }

    /** The timer above does not count while the phone sleeps, so this is asked again when it wakes. */
    fun expireQuiet() {
        if (quietUntil.value != 0L && !quiet) setQuiet(0)
    }

    override fun saveToGallery(id: String, done: (String?) -> Unit) {
        work.execute {
            val item = find(id)?.item
            val uri = item?.uri
            val mime = item?.mime.orEmpty()
            val saved = uri != null && mime.startsWith("image/") && runCatching { toGallery(uri, item.name, mime) }.isSuccess
            main.post { done(if (saved) "Saved in Pictures/Trey" else "Could not save this file") }
        }
    }

    private fun toGallery(from: Uri, name: String, mime: String) {
        val resolver = context.contentResolver
        if (from.authority == MediaStore.AUTHORITY) {
            val there = resolver.query(from, arrayOf(MediaStore.MediaColumns.RELATIVE_PATH), null, null, null)
                ?.use { it.moveToFirst() && it.getString(0).orEmpty().startsWith("Pictures/Trey") }
            if (there == true) return
        }
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, fitName(name))
            put(MediaStore.MediaColumns.MIME_TYPE, mime)
            put(MediaStore.MediaColumns.RELATIVE_PATH, "Pictures/Trey/")
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        val row = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: throw IOException("insert refused")
        try {
            resolver.openInputStream(from)!!.use { input -> resolver.openOutputStream(row)!!.use { input.copyTo(it) } }
            resolver.update(row, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
        } catch (e: Throwable) {
            resolver.delete(row, null, null)
            throw e
        }
    }

    override fun sendSecret(text: String): Boolean {
        if (link.value != LinkState.Connected) return false
        server { copy(text, secret = true) }
        return true
    }

    override fun sendClipboard(done: (String?) -> Unit) = ear.send(done)

    override fun askCopying() {
        if (Looper.myLooper() != main.looper) {
            main.post(::askCopying)
            return
        }
        if (ear.copying() != Copying.Ask) return
        runCatching {
            context.startActivity(
                Intent(context, AskActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION),
            )
        }
    }

    override fun hideSide(hidden: Boolean) {
        store.sideHidden = hidden
        sideHidden.value = hidden
        away()
    }

    override fun openSidePanel() {
        openAsk.tryEmit(SystemClock.uptimeMillis())
    }

    override fun stopRinging() = ringer.stop()

    // Copied here

    fun copy(text: String, secret: Boolean) = server { if (!quiet && copy(text, secret)) copied.tryEmit(Unit) }

    fun thumbOfFile(file: File, mime: String) = outbox.thumb(null, file, mime)

    /** [file] is Ear's copy of the picture: core drops it when the laptop has it or something newer was copied. */
    fun copyPicture(file: File, name: String, mime: String, thumb: ByteArray?) {
        server {
            if (quiet) {
                file.delete()
                return@server
            }
            val offer = Offer(newId("s"), name, mime, file.length(), file.lastModified(), thumb)
            val open = { offset: Long ->
                runCatching<Opened> {
                    Opened.Ready(fileSource(context, Uri.fromFile(file), offset, name, mime, offer.mtime) {})
                }.getOrDefault(Opened.No("gone"))
            }
            if (offerCopy(offer, open) { file.delete() }) copied.tryEmit(Unit)
        }
    }

    /** A code found in the notification [key]. Messaging apps post the same one again and again. */
    fun code(key: String, code: String, from: String, app: String) {
        if (!prefs.value.codesOnLaptop || quiet) return
        val found = Code(key, code, from, app, SystemClock.elapsedRealtime())
        if (link.value == LinkState.Connected) send(found) else lateCode = found
    }

    private fun send(found: Code) = server {
        val now = SystemClock.elapsedRealtime()
        codes.values.removeAll { now - it > 10 * 60_000L }
        val once = "${found.key} ${found.code}"
        if (once !in codes && code(found.code, found.from, found.app)) codes[once] = now
        else return@server
        if (lateCode === found) lateCode = null
    }

    /** The laptop says after the welcome whether it wants codes, so this tries a little later, and once more. */
    private fun sendLateCode() {
        for (wait in longArrayOf(1500, 5000)) {
            control.schedule({
                lateCode?.takeIf { SystemClock.elapsedRealtime() - it.at < CODE_KEPT && !quiet }?.let(::send)
            }, wait, TimeUnit.MILLISECONDS)
        }
    }

    // What the system and the screens allow

    /** A screen of Trey came to the front or left it. */
    fun screen(front: Boolean) {
        screens += if (front) 1 else -1
        away()
    }

    fun away() {
        sideAway.value = sideHidden.value || inFront || quiet || ear.front?.let(::paymentApp) == true
    }

    /** Safe from any thread. A changed one is told to the laptop at once. */
    fun checkHealth() {
        if (Looper.myLooper() != main.looper) {
            main.post(::checkHealth)
            return
        }
        val now = Health(
            power.isIgnoringBatteryOptimizations(context.packageName),
            context.getSystemService(NotificationManager::class.java).areNotificationsEnabled(),
            Settings.canDrawOverlays(context),
            ear.copying(),
            mayReadCodes(context),
        )
        if (now == health.value) return
        health.value = now
        server { statusChanged() }
    }

    /** The set-up by cable allows these while Trey runs. */
    private fun watchSystem() {
        val ops = context.getSystemService(AppOpsManager::class.java)
        val listener = AppOpsManager.OnOpChangedListener { _, _ ->
            val now = Runnable {
                ear.sync()
                checkHealth()
            }
            main.post(now)
            // The answer to "may draw" can lag behind the change.
            main.postDelayed(now, 1000)
        }
        for (op in listOf(AppOpsManager.OPSTR_SYSTEM_ALERT_WINDOW, SENSITIVE_NOTIFICATIONS)) {
            runCatching { ops.startWatchingMode(op, context.packageName, listener) }
        }
    }

    private fun textItem(id: String, text: String, direction: Direction, state: ItemState): BarItem {
        val link = isLink(text)
        val line = text.trim().lineSequence().firstOrNull().orEmpty().take(60)
        val name = if (link) line.substringAfter("://").removePrefix("www.") else line
        return BarItem(
            id, direction, if (link) Kind.Link else Kind.Text, name, System.currentTimeMillis(), state, text = text,
        )
    }

    fun sendLastPhoto(missing: ((String) -> Unit)? = null) {
        work.execute {
            val photo = roll.lastPhoto()
            if (photo != null) send(listOf(photo)) else if (missing != null) {
                main.post { missing("No photo available") }
            }
        }
    }

    override fun cancel(id: String) = work.execute {
        server { cancel(id) }
        cancelled(id)
    }

    override fun remove(id: String) = work.execute {
        if (synchronized(lock) { recs.any { !it.over && (it.item.id == id || it.item.batch == id) } }) {
            server { cancel(id) }
            cancelled(id)
        }
        take { it.item.id == id || it.item.batch == id }
    }

    private fun take(which: (Rec) -> Boolean) {
        val gone = edit { recs.filter(which).also { recs.removeAll(it.toSet()) } }
        for (rec in gone) {
            inbox.drop(rec.item.id)
            discard(rec)
        }
    }

    override fun retry(id: String) {
        work.execute {
            val rec = find(id) ?: return@execute
            val item = rec.item
            if (item.direction != Direction.ToLaptop || item.state != ItemState.Failed) return@execute
            if (item.uri == null && item.text == null) return@execute
            store.cancel(id)
            server { cancel(id) }
            val new = newId(if (item.text != null) "t" else "s")
            rec.item = item.copy(
                id = new, state = ItemState.Waiting, why = null, done = 0, bytesPerSecond = 0,
                at = System.currentTimeMillis(),
            )
            edit {
                recs.remove(rec)
                recs.add(0, rec)
            }
            val text = item.text
            if (text != null) server {
                if (!wanted(rec)) return@server
                val how = if (rec.note) noteHow(new) else "share"
                if (how != null) text(OutText(new, text, how))
            } else {
                val offer = offerOf(rec)
                server { offer(offer) }
            }
        }
    }

    // Screens

    override fun loadMoreShots() = roll.more()

    private fun rollChanged(all: List<Shot>, added: List<Shot>, gone: List<String>) {
        shots.value = all
        if (!prefs.value.shotsOnLaptop) return
        if (gone.isNotEmpty()) server { shotsGone(gone) }
        if (added.isNotEmpty() && link.value == LinkState.Connected) {
            val info = roll.info(added, 60)
            server { shotsAdded(info) }
        }
    }

    override fun refresh() {
        work.execute {
            photoAccess.value = roll.access()
            main.post {
                ear.sync()
                checkHealth()
            }
            localAddresses()?.let { addresses.value = it }
            roll.reload()
            server { statusChanged() }
        }
    }

    override fun update(prefs: Prefs) {
        this.prefs.value = prefs
        store.prefs = prefs
        main.post {
            ear.sync()
            checkHealth()
        }
        server { statusChanged() }
    }

    /** Android drops broadcasts while the screen is off: held while the pairing screen or the search for the laptop needs them. */
    private fun listenForLaptop() = synchronized(multicast) {
        if (pairingOpen || store.peer != null && link.value == LinkState.Searching) multicast.acquire()
        else if (multicast.isHeld) multicast.release()
    }

    override fun openPairing() {
        pairingOpen = true
        listenForLaptop()
        server {
            start()
            openPairing()
        }
    }

    override fun closePairing() {
        pairingOpen = false
        listenForLaptop()
        pairing.value = Pairing.Closed
        server {
            closePairing()
            if (store.peer == null) stop()
        }
    }

    override fun answerPairing(yes: Boolean) = server { answerPairing(yes) }

    override fun forget() = server { forget() }

    /** Server, foreground service and the rest that only exists while paired. */
    fun startLink() {
        if (store.peer == null) return
        server { start() }
        LinkService.start(context)
        LinkService.watch(context)
    }

    // PhoneHost

    override val name: String
        get() = Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME)?.ifBlank { null } ?: Build.MODEL

    override val app: String = context.packageManager.getPackageInfo(context.packageName, 0).versionName ?: "1"

    override fun peer(): Peer? = store.peer

    override fun savePeer(peer: Peer) {
        store.peer = peer
        laptop.value = peer.name
        link.value = LinkState.Searching
        listenForLaptop()
        main.post {
            startLink()
            ear.sync()
            publishShortcut(context, peer.name)
        }
    }

    override fun forgetPeer() {
        store.peer = null
        laptop.value = null
        link.value = LinkState.Unpaired
        listenForLaptop()
        recentClips.value = emptyList()
        laptopInfo.value = LaptopInfo()
        captureAsk.value = null
        lateCode = null
        val dropped = edit {
            val theirs = recs.filter { it.item.direction == Direction.FromLaptop || it.item.state != ItemState.Done }
            recs.removeAll(theirs.toSet())
            theirs
        }
        dropped.forEach(::discard)
        store.partialIds().forEach(inbox::drop)
        store.dropCancels()
        removeShortcut(context)
        main.post {
            held = null
            ringer.stop()
            ear.stop()
            checkHealth()
        }
        // Later, so a `forget` frame still gets out; not at all if the owner is pairing again.
        control.schedule({
            if (store.peer == null) {
                if (!pairingOpen) server.stop()
                main.post { if (store.peer == null) LinkService.stop(context) }
            }
        }, 1500, TimeUnit.MILLISECONDS)
    }

    override fun status() = PhoneStatus(
        battery, charging, prefs.value.shotsOnLaptop && roll.access() != PhotoAccess.None, localAddresses() ?: addresses.value,
        lacks(), if (ear.canPull()) features + "clipboard-pull" else features, (quietUntil.value - System.currentTimeMillis()).coerceAtLeast(0),
    )

    /** What the owner wants and the system does not allow yet. */
    private fun lacks(): List<String> {
        val wanted = prefs.value
        val can = health.value
        return listOfNotNull(
            "bar".takeIf { wanted.sideBar && !can.mayDraw },
            "copy".takeIf { wanted.clipboardToLaptop && (can.copying == Copying.Cable || !can.mayDraw) },
            "codes".takeIf { wanted.codesOnLaptop && !can.codes },
        )
    }

    private fun waiting() = synchronized(lock) {
        recs.filter { it.item.direction == Direction.ToLaptop && !it.over }.asReversed()
    }

    override fun waitingOffers(): Sequence<Offer> = waiting().asSequence()
        .filter { it.item.text == null && it.item.uri != null && wanted(it) }
        .map(::offerOf)

    /** Core asks on every new link, also one that replaces the old one: the cancels go along. */
    override fun waitingTexts(): List<OutText> {
        store.cancels().forEach { id -> server { cancel(id) } }
        val now = System.currentTimeMillis()
        return waiting().mapNotNull { rec ->
            rec.item.text?.let {
                val stale = now - rec.item.at > 60_000
                if (rec.note) noteHow(rec.item.id)?.let { how -> OutText(rec.item.id, it, how) }
                else OutText(rec.item.id, it, old = stale)
            }
        }
    }

    override fun open(id: String, offset: Long): Opened {
        touch()
        if (id.startsWith("m-")) {
            return if (prefs.value.shotsOnLaptop) roll.open(id, offset) else Opened.No("denied")
        }
        val rec = find(id)
        val item = rec?.item
        if (rec == null || item == null || item.direction != Direction.ToLaptop || item.uri == null) return Opened.No("gone")
        val uri = rec.copy?.let(Uri::fromFile) ?: item.uri
        fun source(from: Uri) =
            fileSource(context, from, offset, item.name, item.mime ?: "application/octet-stream", rec.mtime) { paused(id) }
        return try {
            val located = uri.authority == MediaStore.AUTHORITY &&
                context.checkSelfPermission(Manifest.permission.ACCESS_MEDIA_LOCATION) == PackageManager.PERMISSION_GRANTED
            // Only camera roll uris have an unredacted original.
            val source = (if (located) runCatching { source(MediaStore.setRequireOriginal(uri)) }.getOrNull() else null) ?: source(uri)
            edit { rec.item = rec.item.copy(state = ItemState.Moving, why = null, done = offset) }
            Opened.Ready(source)
        } catch (e: Exception) {
            val why = if (e is FileNotFoundException || e is SecurityException) "gone" else "unreadable"
            fail(id, why)
            Opened.No(why)
        }
    }

    override fun sent(id: String, done: Long, size: Long) = progress(id, done, size)

    override fun received(id: String, done: Long, size: Long) = progress(id, done, size)

    override fun busy() = touch()

    private fun progress(id: String, done: Long, size: Long) {
        touch()
        val rec = find(id) ?: return
        edit(save = false) {
            if (rec.over) return@edit
            val speed = rec.pace.add(done - rec.item.done)
            rec.item = rec.item.copy(state = ItemState.Moving, done = done, size = size, bytesPerSecond = speed)
        }
    }

    /** A pipe closed before the end. */
    override fun paused(id: String) {
        val rec = find(id) ?: return
        edit {
            if (rec.item.state == ItemState.Moving && rec.item.done < rec.item.size) {
                rec.item = rec.item.copy(state = ItemState.Waiting, bytesPerSecond = 0)
            }
        }
    }

    override fun delivered(id: String) {
        val rec = find(id) ?: return
        if (rec.item.direction != Direction.ToLaptop) return
        thumbs.remove(id)
        edit {
            rec.item = rec.item.copy(
                state = ItemState.Done, why = null, done = rec.item.size, bytesPerSecond = 0, at = System.currentTimeMillis(),
            )
            shrinkOutbox()
        }
    }

    private fun shrinkOutbox() {
        var total = recs.sumOf { if (it.copy != null) it.item.size else 0 }
        for (rec in recs.filter { it.copy != null && it.item.state == ItemState.Done && !it.item.pinned }.sortedBy { it.item.at }) {
            if (total <= OUTBOX_LIMIT) return
            outbox.delete(rec.copy!!)
            total -= rec.item.size
            rec.copy = null
            rec.item = rec.item.copy(uri = null)
        }
    }

    private fun fail(id: String, why: String): Rec? {
        val rec = find(id) ?: return null
        edit { rec.item = rec.item.copy(state = ItemState.Failed, why = why, bytesPerSecond = 0) }
        return rec
    }

    override fun failed(id: String, why: String) {
        val rec = fail(id, why) ?: return
        if (rec.item.direction == Direction.FromLaptop) {
            inbox.drop(id)
            if (!front && !quiet) notices.failed(rec.item)
        }
    }

    /** Stopped here or on the laptop. */
    override fun cancelled(id: String) {
        store.cancel(id)
        inbox.drop(id)
        take { it.item.id == id || it.item.batch == id && !it.over }
    }

    override fun linkChanged(connected: Boolean) {
        if (connected) {
            main.post {
                held = null
                ear.connected()
            }
            link.value = LinkState.Connected
            listenForLaptop()
            sendLateCode()
        } else {
            link.value = if (store.peer == null) LinkState.Unpaired else LinkState.Searching
            // Its battery and player are not known any more.
            laptopInfo.value = LaptopInfo()
            listenForLaptop()
            edit {
                recs.filter { it.item.state == ItemState.Moving }
                    .forEach { it.item = it.item.copy(state = ItemState.Waiting, bytesPerSecond = 0) }
            }
        }
    }

    override fun pairing(state: PairState) {
        pairing.value = when (state) {
            PairState.Closed -> Pairing.Closed
            PairState.Looking -> Pairing.Looking
            is PairState.Compare -> Pairing.Compare(state.laptop, state.code, state.saidYes)
            is PairState.Failed -> Pairing.Failed(state.why)
        }
    }

    override fun shots(before: Long?, limit: Int): List<ShotInfo> =
        if (prefs.value.shotsOnLaptop) roll.shots(before, limit) else emptyList()

    override fun log(line: String) {
        // To see it: adb shell setprop log.tag.Trey DEBUG
        val tag = "Trey"
        if (Log.isLoggable(tag, Log.DEBUG)) Log.d(tag, line)
    }

    // Files from the laptop

    override fun receive(put: Put): Receive {
        touch()
        val answer = inbox.receive(put)
        // Saved before, but the chip missed it.
        if (answer is Receive.Saved) find(put.id)?.takeIf { !it.over }?.let { rec ->
            edit { rec.item = rec.item.copy(state = ItemState.Done, done = put.size) }
        }
        return answer
    }

    private fun incoming(put: Put, mime: String, state: ItemState, done: Long, why: String? = null, uri: Uri? = null, name: String = put.name): Rec {
        val item = BarItem(
            put.id, Direction.FromLaptop, kindOf(mime), name, System.currentTimeMillis(), state,
            size = put.size, done = done, why = why, uri = uri, mime = mime, batch = put.batch?.id, of = put.batch?.of ?: 1,
        )
        return Rec(item, batch = put.batch).also(::add)
    }

    override fun started(put: Put, mime: String, offset: Long) {
        if (!store.cancelled(put.id, put.batch?.id)) incoming(put, mime, ItemState.Moving, offset)
    }

    override fun saved(put: Put, mime: String, uri: Uri, name: String) {
        val rec = incoming(put, mime, ItemState.Done, put.size, uri = uri, name = name)
        if (!front && !quiet) notices.arrived(rec.item) {
            synchronized(lock) { recs.map { it.item }.filter { it.thing == rec.item.thing && it.state == ItemState.Done } }
        }
    }

    override fun broken(put: Put, mime: String, why: String) {
        if (store.cancelled(put.id, put.batch?.id)) return
        val rec = incoming(put, mime, ItemState.Failed, 0, why)
        if (!front && !quiet) notices.failed(rec.item)
    }

    override fun text(id: String, text: String, how: String, secret: Boolean) = text(id, text, how, secret, old = false)

    override fun text(id: String, text: String, how: String, secret: Boolean, old: Boolean) {
        if (store.finished(id) != null) return
        // A note and a text that waited long stay off the clipboard. Quiet suppresses passive laptop copies.
        // A private one never comes by itself: somebody pasted it for this phone.
        val allowWrite = (secret || (prefs.value.clipboardFromLaptop && !(quiet && how == "copy")))
        if (allowWrite && shouldWriteFromLaptop(text, secret, old, how, held = null, earHears = false)) {
            val seq = clipSeq.incrementAndGet()
            main.post { if (seq == clipSeq.get()) write(text, secret, old, how) }
        }
        if (!secret && !(quiet && how == "copy")) remember(text, fromLaptop = true)
        if (how != "share" && how != "inbox") return
        val rec = Rec(textItem(id, text.take(MAX_TEXT), Direction.FromLaptop, ItemState.Done))
        add(rec)
        store.finish(id, "")
        if (!front && !quiet) notices.arrived(rec.item) { emptyList() }
    }

    /** Not again while it is still there: every write makes keyboards offer it as new. */
    private fun write(text: String, secret: Boolean, old: Boolean, how: String) {
        if (!shouldWriteFromLaptop(text, secret, old, how, held, ear.hears)) return
        val clip = ClipData.newPlainText("Trey", text)
        if (secret) clip.description.extras = PersistableBundle().apply { putBoolean(SENSITIVE, true) }
        val written = onClipboard(clip)
        held = text.takeIf { written && !secret }
    }

    private fun onClipboard(clip: ClipData): Boolean {
        ear.wrote()
        return runCatching { context.getSystemService(ClipboardManager::class.java).setPrimaryClip(clip) }.isSuccess
    }

    override fun linkOpen(id: String, url: String): Boolean {
        if (!isValidWebUrl(url)) return false
        if (store.finished(id) != null) return true
        val uri = Uri.parse(url.trim()).normalizeScheme()
        // On the bar like a link that was sent, under the host's name: a tap opens it.
        val item = textItem(id, url.trim(), Direction.FromLaptop, ItemState.Done).copy(name = uri.host.orEmpty())
        add(Rec(item))
        store.finish(id, "")
        main.post {
            if (prefs.value.autoOpenLinks && inFront && !quiet) {
                start(context, Intent(Intent.ACTION_VIEW, uri))
            } else if (!front && !quiet) {
                notices.arrived(item) { emptyList() }
            }
        }
        return true
    }

    override fun quietSet(ms: Long) = setQuiet(ms)

    override fun canPullClipboard(): Boolean = ear.canPull()

    override fun isQuiet(): Boolean = quiet

    override fun readClipboard(reply: (String?, Boolean, ByteArray?) -> Unit) = ear.pull(reply)

    override fun captureAsked(scan: Boolean) {
        captureAsk.value = CaptureAsk(scan, System.currentTimeMillis())
        if (!front && !quiet) notices.capture(scan)
    }

    override fun laptopStatus(status: LaptopStatus) {
        laptopInfo.update {
            it.copy(
                battery = status.battery, charging = status.charging, media = status.media, playing = status.playing,
                title = status.title, muted = status.muted, canControl = status.canControl,
            )
        }
    }

    override fun peerFeatures(features: Set<String>) = laptopInfo.update { it.copy(features = features) }

    override fun picture(data: ByteArray, mime: String) {
        if (!prefs.value.clipboardFromLaptop || quiet) return
        val seq = clipSeq.incrementAndGet()
        work.execute {
            runCatching {
                val folder = File(context.cacheDir, "pasted").apply { mkdirs() }
                // A new name each time, so no app shows the one before from its cache.
                val file = File(folder, "${UUID.randomUUID()}.${if (mime == "image/png") "png" else "jpg"}")
                file.writeBytes(data)
                // The ones before may still be pasted somewhere.
                folder.listFiles()?.sortedByDescending { it.lastModified() }?.drop(PASTED_KEPT)?.forEach { it.delete() }
                val clip = ClipData.newUri(context.contentResolver, "Trey", outbox.uriOf(file))
                main.post {
                    if (seq != clipSeq.get()) return@post
                    onClipboard(clip)
                    held = null
                }
                if (prefs.value.saveLaptopPictures) {
                    toGallery(Uri.fromFile(file), "From laptop ${day(System.currentTimeMillis(), "yyyy-MM-dd HH.mm.ss")}.${file.extension}", mime)
                }
            }.onFailure { log("picture: ${it.javaClass.simpleName}") }
        }
    }

    override fun ring(on: Boolean) {
        main.post {
            if (on) ringer.start()
            // Said even when it was not ringing, so the laptop's button does not stick.
            else if (ringing.value) ringer.stop() else server { ring(false) }
        }
    }

    // The phone's own state

    private val touched = AtomicLong()

    /** Holds the CPU and Wi-Fi awake until about 3 s after the last byte. Asking the system takes time, so only once a second. */
    private fun touch() {
        val now = SystemClock.elapsedRealtime()
        val last = touched.get()
        if (now - last < 1000 || !touched.compareAndSet(last, now)) return
        synchronized(wake) {
            wake.acquire(10 * 60_000L)
            fast.acquire()
            main.removeCallbacks(rest)
            main.postDelayed(rest, 4000)
        }
    }

    private val rest = Runnable {
        synchronized(wake) {
            if (wake.isHeld) wake.release()
            if (fast.isHeld) fast.release()
        }
    }

    private fun watchBattery() {
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(c: Context, intent: Intent) = batteryIs(intent)
        }
        context.registerReceiver(receiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))?.let(::batteryIs)
    }

    private fun batteryIs(intent: Intent) {
        val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
        val percent = if (level >= 0 && scale > 0) level * 100 / scale else null
        val plugged = intent.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) != 0
        if (percent == battery && plugged == charging) return
        battery = percent
        charging = plugged
        server { if (boundPort != 0) statusChanged() }
    }

    private val networkChanged = object : Runnable {
        override fun run() {
            val now = localAddresses()
            if (now == null) {
                main.postDelayed(this, 1000)
                return
            }
            addresses.value = now
            server {
                addressesAre(now)
                statusChanged()
            }
        }
    }

    private fun watchNetworks() {
        val callback = object : ConnectivityManager.NetworkCallback() {
            private fun soon() {
                main.removeCallbacks(networkChanged)
                main.postDelayed(networkChanged, 500)
            }

            override fun onAvailable(network: Network) = soon()
            override fun onLost(network: Network) = soon()
            override fun onLinkPropertiesChanged(network: Network, properties: LinkProperties) = soon()
        }
        // A hotspot and a cable are no networks of the phone's own, so Android tells of them like this.
        val tethering = object : BroadcastReceiver() {
            override fun onReceive(c: Context, intent: Intent) {
                main.removeCallbacks(networkChanged)
                main.postDelayed(networkChanged, 1500)
            }
        }
        val states = IntentFilter("android.net.wifi.WIFI_AP_STATE_CHANGED").apply { addAction("android.hardware.usb.action.USB_STATE") }
        ContextCompat.registerReceiver(context, tethering, states, ContextCompat.RECEIVER_EXPORTED)
        // VPNs too: Tailscale is one of the lanes.
        val all = NetworkRequest.Builder().removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build()
        runCatching { connectivity.registerNetworkCallback(all, callback) }
    }

    /** Null when they cannot be listed just now. */
    @Suppress("DEPRECATION")
    private fun localAddresses(): List<String>? = runCatching {
        val mobile = connectivity.allNetworks.mapNotNull { network ->
            val can = connectivity.getNetworkCapabilities(network)
            val cellular = can != null && can.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) &&
                !can.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
            if (cellular) connectivity.getLinkProperties(network)?.interfaceName else null
        }.toSet()
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { face -> face.isUp && !face.isLoopback && face.name !in mobile && MOBILE_PREFIXES.none { face.name.startsWith(it) } }
            .flatMap { it.inetAddresses.toList() }
            .filterIsInstance<Inet4Address>()
            .mapNotNull { it.hostAddress }
    }.getOrNull()

    private fun watchScreen() {
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(c: Context, intent: Intent) {
                if (intent.action == Intent.ACTION_SCREEN_OFF) recentClips.value = emptyList() else expireQuiet()
            }
        }
        val filter = IntentFilter(Intent.ACTION_SCREEN_OFF).apply { addAction(Intent.ACTION_SCREEN_ON) }
        context.registerReceiver(receiver, filter)
    }

    // Last: the callbacks registered here may use anything above.
    init {
        restore()
        photoAccess.value = roll.access()
        watchBattery()
        watchNetworks()
        watchSystem()
        watchScreen()
        // Quiet from before Trey was stopped.
        if (quiet) main.postDelayed(quietOver, quietUntil.value - System.currentTimeMillis()) else expireQuiet()
        listenForLaptop()
        away()
        // Before the first welcome: it says what is lacking.
        checkHealth()
        refresh()
    }
}
