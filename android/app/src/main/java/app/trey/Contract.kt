package app.trey

import android.net.Uri
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow

enum class LinkState { Unpaired, Searching, Connected }
enum class Direction { ToLaptop, FromLaptop }
enum class Kind { Photo, Video, Audio, File, Text, Link }
enum class ItemState { Waiting, Moving, Done, Failed }

/** One thing that crossed the bar or is about to. A change arrives as a new object with the same id. */
data class BarItem(
    val id: String,
    val direction: Direction,
    val kind: Kind,
    val name: String,
    val at: Long,
    val state: ItemState,
    val size: Long = 0,
    val done: Long = 0,
    val bytesPerSecond: Long = 0,
    /** A why-code from docs/PROTOCOL.md when Failed. */
    val why: String? = null,
    /** The source when it goes to the laptop, the saved file when it came from there. */
    val uri: Uri? = null,
    val mime: String? = null,
    val text: String? = null,
    /** Same value for things sent in one move. */
    val batch: String? = null,
    /** How many things that move was about. */
    val of: Int = 1,
    /** Held on the pinned shelf across scrolls and auto-close. */
    val pinned: Boolean = false,
)

/** A non-secret text or link kept in RAM only for quick re-copying or sending. */
data class ClipItem(
    val id: String,
    val text: String,
    val isLink: Boolean,
    val fromLaptop: Boolean,
    val at: Long,
)

/** Latest battery, media, and remote-control capability state reported by the paired laptop. */
data class LaptopInfo(
    val battery: Int? = null,
    val charging: Boolean = false,
    val media: Boolean = false,
    val playing: Boolean = false,
    val title: String = "",
    val muted: Boolean = false,
    val canControl: Boolean = false,
    val features: Set<String> = emptySet(),
)

/** A photo or video in this phone's camera roll. */
data class Shot(
    val id: Long,
    val uri: Uri,
    val name: String,
    val mime: String,
    val size: Long,
    val taken: Long,
    val lengthMs: Long,
) {
    val isVideo get() = mime.startsWith("video/")
}

enum class PhotoAccess { None, Some, All }

sealed interface Pairing {
    data object Closed : Pairing
    data object Looking : Pairing
    /** code is six digits without a space. */
    data class Compare(val laptop: String, val code: String, val saidYes: Boolean) : Pairing
    /** why: "refused" here, "no" from the laptop, "timeout" or "broken". */
    data class Failed(val why: String) : Pairing
}

enum class Side { Left, Right }
enum class SideSize { Small, Medium, Large }

data class Prefs(
    /** What is copied on the laptop can be pasted here. */
    val clipboardFromLaptop: Boolean = true,
    val shotsOnLaptop: Boolean = true,
    /** What is copied here can be pasted on the laptop. */
    val clipboardToLaptop: Boolean = true,
    /** One-time codes out of messages show on the laptop. */
    val codesOnLaptop: Boolean = true,
    /** The bar at the edge of the phone. */
    val sideBar: Boolean = true,
    val side: Side = Side.Left,
    /** Its centre, as a part of the screen's height. */
    val sideAt: Float = 0.22f,
    val sideSize: SideSize = SideSize.Medium,
    /** Optional edge-swipe-to-open with a slim gesture exclusion (off by default so Android Back wins). */
    val swipeOpen: Boolean = false,
    /** Open incoming link.open URLs right away while Trey is in front and not quiet. */
    val autoOpenLinks: Boolean = false,
    /** Save incoming laptop clipboard pictures into Pictures/Trey automatically. */
    val saveLaptopPictures: Boolean = false,
    /** The open bar's centre, as a part of the screen's height; null until the owner carried it somewhere. */
    val panelAt: Float? = null,
    /** One tap opens the bar, unless the owner wants two. */
    val doubleTapOpen: Boolean = false,
    /** Nothing at the edge until something is dragged or arrives, or the owner asks for the bar. */
    val autoHideSide: Boolean = false,
)

/** Whether Trey hears that something is copied in another app. */
enum class Copying {
    On,

    /** Only once the app it was copied in is left. */
    Late,

    /** Android's question about the device log waits for the owner. It comes back after every start of Trey. */
    Ask,

    /** The laptop has to allow it once, over the cable. */
    Cable,
}

/** What the system lets Trey do, whatever the owner has switched on. Without the first two the devices lose each other when the screen is off. */
data class Health(
    val mayRunInBackground: Boolean,
    val notificationsAllowed: Boolean,
    /** "Display over other apps": without it there is no bar at the edge, and nothing can be read when it is copied. */
    val mayDraw: Boolean = true,
    val copying: Copying = Copying.On,
    /** May read codes out of notifications. Only the cable set-up allows it. */
    val codes: Boolean = true,
)

/** Everything the screens need. Functions return at once and never throw for network reasons. */
interface TreyBar {
    val link: StateFlow<LinkState>
    val laptop: StateFlow<String?>

    /** Newest first. */
    val items: StateFlow<List<BarItem>>

    /** Newest first, as far as loaded. */
    val shots: StateFlow<List<Shot>>
    val photoAccess: StateFlow<PhotoAccess>
    val pairing: StateFlow<Pairing>
    val prefs: StateFlow<Prefs>
    val health: StateFlow<Health>

    /** The bar at the edge has to go now: Trey itself or a payment app is in front, or the owner hid it. */
    val sideAway: StateFlow<Boolean>

    /** Something was copied on this phone and went to the laptop's clipboard by itself. */
    val copied: SharedFlow<Unit>

    /** The laptop is looking for this phone, so it makes a noise. */
    val ringing: StateFlow<Boolean>

    /** This phone's local addresses, to type on the laptop when it does not find the phone by itself. */
    val addresses: StateFlow<List<String>>

    /** Last 5 non-secret text/link clips in RAM only. Cleared on screen-off/lock and unpair. */
    val recentClips: StateFlow<List<ClipItem>>

    /** Epoch millis until timed quiet mode ends (0 when active). */
    val quietUntil: StateFlow<Long>

    /** Latest battery, media and capability state from the paired laptop. */
    val laptopInfo: StateFlow<LaptopInfo>

    fun send(shots: List<Shot>)

    /** [taken] runs on the main thread once everything is read or copied. Until then the permission to read has to live. */
    fun send(uris: List<Uri>, mime: String? = null, taken: () -> Unit = {})

    /** Sends a picked folder as one ZIP. [taken] as in [send]. */
    fun sendFolder(treeUri: Uri, taken: () -> Unit = {}) {}
    fun sendText(text: String)

    /** Send a note (`how:"inbox"`) straight to the laptop bar items without touching clipboards. */
    fun sendNote(text: String)

    /** Ask the paired laptop to open an HTTP(S) URL. False if invalid or unavailable. */
    fun openLinkOnLaptop(url: String): Boolean

    /** Pin or unpin an item/thing on the holding shelf (at most 4 pinned). */
    fun pin(id: String, pinned: Boolean)

    /** Timed quiet mode in ms (e.g. 900_000, 3_600_000, or 0 to resume). */
    fun setQuiet(durationMs: Long)

    /** Send a remote control command to the laptop: "play-pause", "next", "mute", "lock", "sleep". */
    fun laptopCommand(cmd: String)

    /** Save a received or clipboard image item into Pictures/Trey. */
    fun saveToGallery(id: String, done: (String?) -> Unit = {})

    /** Text its app marks as private: only to the laptop's clipboard, never shown or kept. False when the laptop is away. */
    fun sendSecret(text: String): Boolean

    /** Puts what was copied on the bar, from anywhere: no screen of Trey has to be in front. [done] gets a line when nothing went, else null. */
    fun sendClipboard(done: (String?) -> Unit)

    /** Brings up Android's question, see [Copying.Ask]. Only after a tap: it opens a small screen. */
    fun askCopying()

    /** Until the owner shows it again. */
    fun hideSide(hidden: Boolean)

    /** Opens the bar at the edge over whatever app is in front. */
    fun openSidePanel()
    fun stopRinging()

    /** [id] is a thing or a batch: then what is left of it. */
    fun cancel(id: String)
    fun retry(id: String)

    /** [id] is a thing or a batch. What has not crossed yet is cancelled. */
    fun remove(id: String)
    fun loadMoreShots()

    /** Call when a screen comes back to the front: permissions may have changed in system settings. */
    fun refresh()

    fun openPairing()
    fun closePairing()
    fun answerPairing(yes: Boolean)
    fun forget()
    fun update(prefs: Prefs)
}
