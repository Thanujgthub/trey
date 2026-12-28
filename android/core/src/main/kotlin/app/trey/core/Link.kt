package app.trey.core

import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.LinkedBlockingQueue

/** The sending side of one link: everything is written by its one sender thread, in order. */
internal class Link(val conn: Conn, private val log: (String) -> Unit) {
    private val queue = LinkedBlockingQueue<() -> JSONObject?>()

    @Volatile var ended = false
        private set

    /** What the laptop said with `want`. It goes with this link. */
    @Volatile var wantsCodes = false

    /** Set before start(), then only touched by the sender thread. */
    var lastStatus: PhoneStatus? = null

    /** Camera roll queries and waiting offers, so a slow one does not delay `pong`. */
    val slow = serialExecutor("trey-shots")

    fun send(json: JSONObject) = post { json }

    fun post(item: () -> JSONObject?) {
        if (!ended) queue.add(item)
    }

    fun start() {
        daemon("trey-send") {
            while (!ended) {
                val item = queue.take()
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
        queue.add { null }
    }
}
