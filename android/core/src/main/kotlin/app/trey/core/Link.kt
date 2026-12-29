package app.trey.core

import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.Semaphore

private val FAST_TYPES = setOf(
    "pong",
    "code",
    "call",
    "cancel",
    "link.open",
    "quiet.set",
    "capture.ask",
    "laptop.cmd",
)

internal fun isFastFrame(json: JSONObject): Boolean {
    val t = json.optString("t")
    return t in FAST_TYPES || (t == "text" && json.optString("how") == "copy")
}

/** The sending side of one link: everything is written by its one sender thread, fastQueue strictly before queue. */
internal class Link(val conn: Conn, private val log: (String) -> Unit) {
    internal val fastQueue = ConcurrentLinkedQueue<() -> JSONObject?>()
    internal val queue = ConcurrentLinkedQueue<() -> JSONObject?>()
    private val items = Semaphore(0)
    private val sentCancels = HashSet<String>()

    @Volatile var ended = false
        private set

    /** What the laptop said with `want`. It goes with this link. */
    @Volatile var wantsCodes = false

    /** The status and the name of the phone last told. Set before start(), then only touched by the sender thread. */
    var lastStatus: Pair<PhoneStatus, String>? = null

    /** Camera roll queries and waiting offers, so a slow one does not delay `pong`. */
    val slow = serialExecutor("trey-shots")

    /** Returns true the first time [id] is marked as sent on this link. */
    @Synchronized
    fun markCancelSent(id: String): Boolean = sentCancels.add(id)

    fun send(json: JSONObject) {
        if (isFastFrame(json)) postFast { json } else post { json }
    }

    fun sendFast(json: JSONObject) = postFast { json }

    fun postFast(item: () -> JSONObject?) {
        if (!ended) {
            fastQueue.add(item)
            items.release()
        }
    }

    fun post(item: () -> JSONObject?) {
        if (!ended) {
            queue.add(item)
            items.release()
        }
    }

    internal fun pollNext(): (() -> JSONObject?)? = fastQueue.poll() ?: queue.poll()

    fun start() {
        daemon("trey-send") {
            while (!ended) {
                try {
                    items.acquire()
                } catch (_: InterruptedException) {
                    break
                }
                if (ended) break
                val item = pollNext() ?: continue
                try {
                    val json = item() ?: continue
                    if (!ended && !conn.send(json)) log("frame too big, dropped")
                } catch (e: IOException) {
                    conn.kill()
                    break
                } catch (e: Throwable) {
                    log("send: ${e.javaClass.simpleName}")
                }
            }
        }
    }

    fun end() {
        ended = true
        items.release()
    }
}
