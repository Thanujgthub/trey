package app.trey.core

import java.io.Closeable
import java.io.IOException

data class Peer(val pin: String, val name: String)

/** [lacks]: what the owner wants and the system does not allow yet, see PROTOCOL.md section 6. */
data class PhoneStatus(
    val battery: Int?,
    val charging: Boolean,
    val photos: Boolean,
    val addrs: List<String>,
    val lacks: List<String> = emptyList(),
    val features: List<String> = emptyList(),
    val quietForMs: Long = 0,
)

data class LaptopStatus(
    val battery: Int? = null,
    val charging: Boolean = false,
    val media: Boolean = false,
    val playing: Boolean = false,
    val title: String = "",
    val muted: Boolean = false,
    val canControl: Boolean = false,
)

data class Batch(val id: String, val n: Int, val of: Int)

class Offer(
    val id: String,
    val name: String,
    val mime: String,
    val size: Long,
    val mtime: Long,
    val thumb: ByteArray? = null,
    val batch: Batch? = null,
    val how: String? = null,
    val paste: Boolean = false,
)

class OutText(val id: String, val text: String, val how: String = "share", val old: Boolean = false)

class ShotInfo(
    val id: String,
    val name: String,
    val mime: String,
    val size: Long,
    val taken: Long,
    val w: Int,
    val h: Int,
    val ms: Long,
    val thumb: ByteArray,
    val screen: Boolean = false,
)

class Put(
    val id: String,
    val name: String,
    val dir: String,
    val mime: String,
    val size: Long,
    val mtime: Long,
    val batch: Batch?,
)

/** Bytes for the laptop, positioned at the requested offset. */
interface Source : Closeable {
    val name: String
    val mime: String
    val size: Long
    val mtime: Long
    fun read(buffer: ByteArray): Int

    /** False when the file changed since it was opened. Asked after the last byte. */
    fun unchanged(): Boolean = true
}

sealed interface Opened {
    class Ready(val source: Source) : Opened
    class No(val why: String) : Opened
}

/** Where bytes from the laptop go. */
interface Sink {
    fun write(buffer: ByteArray, count: Int)

    /** Returns where it was saved. */
    fun finish(): String

    /** The connection broke, keep what is there. */
    fun pause()

    /** Hands the first [offset] bytes already held to [onChunk]. False when they cannot be read. */
    fun readPrefix(offset: Long, onChunk: (ByteArray, Int) -> Unit): Boolean = false

    /** What is there is wrong, drop it. */
    fun discard() {}
}

sealed interface Receive {
    class Go(val offset: Long, val sink: Sink) : Receive
    class Saved(val where: String) : Receive
    class No(val why: String) : Receive
}

/** Thrown by Source or Sink when it is final. Core then sends `failed` on the link and closes the pipe. */
class FinalFailure(val why: String, cause: Throwable? = null) : IOException(why, cause)

sealed interface PairState {
    object Closed : PairState
    object Looking : PairState
    class Compare(val laptop: String, val code: String, val saidYes: Boolean) : PairState

    /** why is "refused" by the owner here, "no" from the laptop, "timeout" or "broken". */
    class Failed(val why: String) : PairState
}

/** Implemented by the Android app. Called on core's threads, may block. */
interface PhoneHost {
    val name: String
    val app: String
    fun peer(): Peer?
    fun savePeer(peer: Peer)
    fun forgetPeer()
    fun status(): PhoneStatus

    /** Read one by one while the link is already up, so making a thumbnail may take its time. */
    fun waitingOffers(): Sequence<Offer>
    fun waitingTexts(): List<OutText>
    fun open(id: String, offset: Long): Opened
    fun sent(id: String, done: Long, size: Long)
    fun delivered(id: String)
    fun receive(put: Put): Receive
    fun received(id: String, done: Long, size: Long)

    /** A long file is being hashed and no progress is told meanwhile: the phone must not fall asleep. */
    fun busy() {}

    /** [secret]: only for the clipboard, never shown or kept. */
    fun text(id: String, text: String, how: String, secret: Boolean)

    /** Extended text receipt carrying [old] for queued replays older than 60 s and [how] = "inbox" notes. */
    fun text(id: String, text: String, how: String, secret: Boolean, old: Boolean) = text(id, text, how, secret)

    /** Laptop asked to open a validated HTTP(S) URL. Return true if handled/accepted. */
    fun linkOpen(id: String, url: String): Boolean = false

    /** Laptop asked to set timed quiet mode (0 resumes). */
    fun quietSet(ms: Long) {}

    /** Lightweight check for clipboard pull eligibility without building a full [PhoneStatus]. */
    fun canPullClipboard(): Boolean = "clipboard-pull" in status().features

    /** Lightweight check for timed quiet mode without building a full [PhoneStatus]. */
    fun isQuiet(): Boolean = status().quietForMs > 0L

    /** Laptop asked the phone to capture a photo or document scan. */
    fun readClipboard(reply: (String?, Boolean, ByteArray?) -> Unit) = reply(null, false, null)
    fun captureAsked(scan: Boolean) {}

    /** Latest laptop battery and media state. */
    fun laptopStatus(status: LaptopStatus) {}

    /** Optional v1 capability list advertised by the laptop on `open as:"link"`. */
    fun peerFeatures(features: Set<String>) {}

    /** A picture copied on the laptop, checked: a PNG or JPEG. */
    fun picture(data: ByteArray, mime: String)

    /** The laptop is looking for this phone, or stopped. */
    fun ring(on: Boolean)

    /** Newest first; fewer than limit means the end. More than limit when several share the last one's `taken`. */
    fun shots(before: Long?, limit: Int): List<ShotInfo>
    fun failed(id: String, why: String)
    fun cancelled(id: String)
    fun linkChanged(connected: Boolean)
    fun pairing(state: PairState)

    /** Diagnostics, never contains file names, text or keys. */
    fun log(line: String)
}
