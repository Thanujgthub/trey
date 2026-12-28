package app.trey

import android.net.Uri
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

data class Prefs(val clipboardFromLaptop: Boolean = true, val shotsOnLaptop: Boolean = true)

/** What the system lets Trey do. False in either means the two will lose each other when the screen is off. */
data class Health(val mayRunInBackground: Boolean, val notificationsAllowed: Boolean)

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

    /** This phone's local addresses, to type on the laptop when it does not find the phone by itself. */
    val addresses: StateFlow<List<String>>

    fun send(shots: List<Shot>)
    fun send(uris: List<Uri>, mime: String? = null)
    fun sendText(text: String)

    /** Text its app marks as private: only to the laptop's clipboard, never shown or kept. False when the laptop is away. */
    fun sendSecret(text: String): Boolean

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
