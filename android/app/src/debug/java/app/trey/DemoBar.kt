package app.trey

import android.Manifest
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.MediaStore
import android.provider.Settings
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private const val PAGE = 200

/** Sample data and pretend transfers, with this phone's real photos. */
class DemoBar(private val context: Context) : TreyBar {
    override val link = MutableStateFlow(LinkState.Connected)
    override val laptop = MutableStateFlow<String?>("MY-LAPTOP")
    override val items = MutableStateFlow(emptyList<BarItem>())
    override val shots = MutableStateFlow(emptyList<Shot>())
    override val photoAccess = MutableStateFlow(PhotoAccess.None)
    override val pairing = MutableStateFlow<Pairing>(Pairing.Closed)
    override val prefs = MutableStateFlow(Prefs())
    override val health = MutableStateFlow(Health(mayRunInBackground = true, notificationsAllowed = true))
    override val addresses = MutableStateFlow(listOf("192.168.1.23", "198.51.100.7"))
    override val sideAway = MutableStateFlow(false)
    override val copied = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    override val ringing = MutableStateFlow(false)
    override val recentClips = MutableStateFlow(
        listOf(ClipItem("demo-clip", "https://example.com/design", isLink = true, fromLaptop = false, System.currentTimeMillis())),
    )
    override val quietUntil = MutableStateFlow(0L)
    override val laptopInfo = MutableStateFlow(
        LaptopInfo(
            battery = 82, media = true, playing = true, title = "Focus mix", canControl = true,
            features = setOf("link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock", "transfer-sha256"),
        ),
    )

    private val main = MainScope()
    private val moves = HashMap<String, Job>()
    private var scene = "home"
    private var loading = false
    private var ended = false
    private var next = 0

    init {
        scene("home")
    }

    fun scene(name: String) {
        scene = name
        moves.values.forEach { it.cancel() }
        moves.clear()
        link.value = when (name) {
            "away" -> LinkState.Searching
            "pair", "compare", "pairfailed" -> LinkState.Unpaired
            else -> LinkState.Connected
        }
        laptop.value = if (name == "long") "Demo Laptop with an extraordinarily long name" else "MY-LAPTOP"
        pairing.value = when (name) {
            "compare" -> Pairing.Compare("MY-LAPTOP", "482913", saidYes = false)
            "pairfailed" -> Pairing.Failed("timeout")
            else -> Pairing.Closed
        }
        items.value = sample(name)
        shots.value = emptyList()
        ended = false
        refresh()
        if (name == "moving") items.value.filter { it.state == ItemState.Moving }.forEach { move(it.id) }
    }

    /** Something happens while the bar at the edge is up. */
    fun act(what: String) {
        fun arrive(name: String, kind: Kind, uri: Uri? = null, mime: String? = null, text: String? = null) =
            items.update {
                listOf(
                    new(name, kind, 24_000_000, uri, mime, text).copy(direction = Direction.FromLaptop, state = ItemState.Done),
                ) + it
            }
        val shot = shots.value.firstOrNull()
        when (what) {
            "arrive" -> arrive("Design notes.pdf", Kind.File)
            "photo" -> arrive(shot?.name ?: "photo.jpg", Kind.Photo, shot?.uri, shot?.mime)
            "text" -> arrive("Room 214, second floor", Kind.Text, text = "Room 214, second floor")
            "longname" -> arrive("తెలుగు पत्र Final final really very final version of the report (27).pdf", Kind.File)
            "fail" -> items.update {
                listOf(new("Holiday video.mp4", Kind.Video).copy(state = ItemState.Failed, why = "full")) + it
            }
            "moving" -> {
                scene = "moving"
                add(new("VID_20261228.mp4", Kind.Video, 24_000_000))
            }
            "ask", "cable" -> health.value = health.value.copy(copying = if (what == "ask") Copying.Ask else Copying.Cable)
            "nodraw" -> health.value = health.value.copy(mayDraw = false)
            "ring" -> ringing.value = true
            "quiet" -> ringing.value = false
            "copied" -> copied.tryEmit(Unit)
            "away" -> link.value = LinkState.Searching
            "back" -> {
                link.value = LinkState.Connected
                items.value.filter { it.state == ItemState.Waiting }.forEach { move(it.id) }
            }
            "right", "left" -> update(prefs.value.copy(side = if (what == "right") Side.Right else Side.Left))
            "small", "medium", "large" -> update(prefs.value.copy(sideSize = SideSize.valueOf(what.replaceFirstChar(Char::uppercase))))
            "hide", "show" -> hideSide(what == "hide")
            "nophotos" -> {
                scene = "nophotos"
                refresh()
            }
            // empty, long, home: the samples of the screens.
            else -> {
                scene(what)
                link.value = LinkState.Connected
            }
        }
    }

    private fun sample(name: String): List<BarItem> {
        val now = System.currentTimeMillis()
        fun item(
            name: String,
            kind: Kind,
            minutes: Int,
            direction: Direction = Direction.ToLaptop,
            state: ItemState = ItemState.Done,
            text: String? = null,
            why: String? = null,
        ) = BarItem(
            id = "demo-${next++}",
            direction = direction,
            kind = kind,
            name = name,
            at = now - minutes * 60_000L,
            state = state,
            size = 24_000_000,
            done = if (state == ItemState.Moving) 10_000_000 else 0,
            bytesPerSecond = if (state == ItemState.Moving) 18_000_000 else 0,
            why = why,
            text = text,
        )
        return when (name) {
            "empty", "nophotos" -> emptyList()
            "moving" -> listOf(
                item("VID_20261228.mp4", Kind.Video, 0, state = ItemState.Moving),
                item("Design notes.pdf", Kind.File, 0, Direction.FromLaptop, ItemState.Moving),
            )
            "away" -> listOf(
                item("Resume final.pdf", Kind.File, 0, state = ItemState.Waiting),
                item("poster-v3.png", Kind.Photo, 1, state = ItemState.Waiting),
            )
            "failed" -> listOf(
                item("Holiday video.mp4", Kind.Video, 1, state = ItemState.Failed, why = "full"),
                item("Resume final.pdf", Kind.File, 3, state = ItemState.Failed, why = "unreadable"),
                item("song.mp3", Kind.Audio, 9, Direction.FromLaptop, ItemState.Failed, why = "gone"),
            )
            "long" -> listOf(
                item("A very long file name that goes on and on, final version 3 (copy).pdf", Kind.File, 2, Direction.FromLaptop),
                item("తెలుగు పత్రం మరియు హిందీ दस्तावेज़ 🎉📷.pdf", Kind.File, 70),
                item("नमस्ते दुनिया 👋 యూనికోడ్", Kind.Text, 2000, text = "नमस्ते"),
            )
            else -> listOf(
                item("Resume final.pdf", Kind.File, 2, Direction.FromLaptop),
                item("example.com/design", Kind.Link, 5, text = "https://example.com/design"),
                item("Room 214, second floor", Kind.Text, 40, Direction.FromLaptop, text = "Room 214, second floor"),
            )
        }
    }

    private fun granted(permission: String) =
        context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    override fun refresh() {
        photoAccess.value = when {
            scene == "nophotos" -> PhotoAccess.None
            Build.VERSION.SDK_INT >= 33 && (granted(Manifest.permission.READ_MEDIA_IMAGES) || granted(Manifest.permission.READ_MEDIA_VIDEO)) -> PhotoAccess.All
            Build.VERSION.SDK_INT >= 34 && granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) -> PhotoAccess.Some
            Build.VERSION.SDK_INT < 33 && granted(Manifest.permission.READ_EXTERNAL_STORAGE) -> PhotoAccess.All
            else -> PhotoAccess.None
        }
        val power = context.getSystemService(PowerManager::class.java)
        health.value = health.value.copy(
            mayRunInBackground = power.isIgnoringBatteryOptimizations(context.packageName),
            mayDraw = Settings.canDrawOverlays(context),
        )
        if (photoAccess.value == PhotoAccess.None) {
            shots.value = emptyList()
        } else {
            ended = false
            load(0, maxOf(shots.value.size, PAGE))
        }
    }

    override fun loadMoreShots() {
        if (!ended && photoAccess.value != PhotoAccess.None) load(shots.value.size, PAGE)
    }

    private fun load(from: Int, count: Int) {
        if (loading) return
        loading = true
        main.launch {
            val page = withContext(Dispatchers.IO) { query(from, count) }
            loading = false
            if (photoAccess.value == PhotoAccess.None) return@launch
            ended = page.size < count
            val all = if (from == 0) page else (shots.value + page).distinctBy { it.id }
            shots.value = all
        }
    }

    private fun query(from: Int, count: Int): List<Shot> {
        val files = MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL)
        val args = Bundle().apply {
            putString(ContentResolver.QUERY_ARG_SQL_SELECTION, "media_type IN (1, 3)")
            putString(ContentResolver.QUERY_ARG_SQL_SORT_ORDER, "date_added DESC, _id DESC")
            putInt(ContentResolver.QUERY_ARG_LIMIT, count)
            putInt(ContentResolver.QUERY_ARG_OFFSET, from)
        }
        val columns = arrayOf("_id", "_display_name", "mime_type", "_size", "datetaken", "date_added", "duration")
        return context.contentResolver.query(files, columns, args, null)?.use { row ->
            buildList {
                while (row.moveToNext()) {
                    val id = row.getLong(0)
                    val mime = row.getString(2) ?: "image/jpeg"
                    val base = if (mime.startsWith("video/")) MediaStore.Video.Media.EXTERNAL_CONTENT_URI
                    else MediaStore.Images.Media.EXTERNAL_CONTENT_URI
                    val taken = if (row.isNull(4)) row.getLong(5) * 1000 else row.getLong(4)
                    add(Shot(id, ContentUris.withAppendedId(base, id), row.getString(1) ?: "", mime, row.getLong(3), taken, row.getLong(6)))
                }
            }
        }.orEmpty()
    }

    private fun add(item: BarItem) {
        items.update { listOf(item) + it }
        move(item.id)
    }

    private fun change(id: String, how: (BarItem) -> BarItem) =
        items.update { all -> all.map { if (it.id == id) how(it) else it } }

    /** Waiting, Moving with progress, Done. Stays Waiting while the laptop is away. */
    private fun move(id: String) {
        if (link.value != LinkState.Connected) return
        moves[id] = main.launch {
            delay(350)
            val size = items.value.find { it.id == id }?.size?.takeIf { it > 0 } ?: 4_000_000
            // The moving scene is slow enough to look at.
            val steps = if (scene == "moving") 600 else 20
            for (step in 0..steps) {
                change(id) {
                    it.copy(
                        state = ItemState.Moving,
                        size = size,
                        done = maxOf(it.done, size * step / steps),
                        bytesPerSecond = 18_000_000,
                    )
                }
                delay(80)
            }
            change(id) { it.copy(state = ItemState.Done, done = size, at = System.currentTimeMillis()) }
        }
    }

    private fun new(name: String, kind: Kind, size: Long = 0, uri: Uri? = null, mime: String? = null, text: String? = null) =
        BarItem(
            "demo-${next++}", Direction.ToLaptop, kind, name, System.currentTimeMillis(), ItemState.Waiting,
            size = size, uri = uri, mime = mime, text = text,
        )

    override fun send(shots: List<Shot>) = shots.forEach {
        add(new(it.name, if (it.isVideo) Kind.Video else Kind.Photo, it.size, it.uri, it.mime))
    }

    override fun send(uris: List<Uri>, mime: String?, taken: () -> Unit) {
        uris.forEach { add(it, mime) }
        taken()
    }

    private fun add(uri: Uri, mime: String?) {
        val type = mime ?: context.contentResolver.getType(uri)
        val name = runCatching {
            context.contentResolver.query(uri, arrayOf("_display_name"), null, null, null)?.use {
                if (it.moveToFirst()) it.getString(0) else null
            }
        }.getOrNull() ?: uri.lastPathSegment.orEmpty()
        val kind = when (type?.substringBefore('/')) {
            "image" -> Kind.Photo
            "video" -> Kind.Video
            "audio" -> Kind.Audio
            else -> Kind.File
        }
        add(new(name, kind, uri = uri, mime = type))
    }

    override fun sendText(text: String) {
        val link = text.startsWith("http://") || text.startsWith("https://")
        add(new(text.take(60), if (link) Kind.Link else Kind.Text, text = text))
    }

    override fun sendNote(text: String) = sendText(text)

    override fun openLinkOnLaptop(url: String) = link.value == LinkState.Connected

    override fun pin(id: String, pinned: Boolean) =
        items.update { all -> all.map { if (it.id == id || it.batch == id) it.copy(pinned = pinned) else it } }

    override fun setQuiet(durationMs: Long) {
        quietUntil.value = if (durationMs > 0) System.currentTimeMillis() + durationMs else 0
        sideAway.value = durationMs > 0
    }

    override fun laptopCommand(cmd: String) {
        laptopInfo.update {
            when (cmd) {
                "play-pause" -> it.copy(playing = !it.playing)
                "mute" -> it.copy(muted = !it.muted)
                else -> it
            }
        }
    }

    override fun saveToGallery(id: String, done: (String?) -> Unit) = done("Saved in Pictures/Trey")

    override fun sendSecret(text: String) = link.value == LinkState.Connected

    override fun sendClipboard(done: (String?) -> Unit) {
        sendText("Room 214, second floor")
        done(null)
    }

    override fun askCopying() {
        health.value = health.value.copy(copying = Copying.On)
    }

    override fun hideSide(hidden: Boolean) {
        sideAway.value = hidden
    }

    override fun openSidePanel() {}

    override fun stopRinging() {
        ringing.value = false
    }

    override fun cancel(id: String) = remove(id)

    override fun retry(id: String) {
        change(id) { it.copy(state = ItemState.Waiting, why = null, done = 0) }
        move(id)
    }

    override fun remove(id: String) {
        moves.remove(id)?.cancel()
        items.update { all -> all.filterNot { it.id == id } }
    }

    override fun openPairing() {
        pairing.value = Pairing.Looking
    }

    override fun closePairing() {
        pairing.value = Pairing.Closed
    }

    override fun answerPairing(yes: Boolean) {
        val asked = pairing.value as? Pairing.Compare ?: return
        if (!yes) {
            pairing.value = Pairing.Failed("no")
            return
        }
        pairing.value = asked.copy(saidYes = true)
        main.launch {
            delay(2500)
            link.value = LinkState.Connected
            pairing.value = Pairing.Closed
        }
    }

    override fun forget() {
        link.value = LinkState.Unpaired
        items.value = emptyList()
    }

    override fun update(prefs: Prefs) {
        this.prefs.value = prefs
    }
}
