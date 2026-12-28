package app.trey.core

import java.io.EOFException
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

private const val BUFFER = 256 shl 10
private const val REPORT_EVERY_NS = 66_000_000L

internal class Transfer(val conn: Conn) {
    val done = CountDownLatch(1)
}

/** The running transfers by id. The newest claim on an id wins. */
internal class Transfers {
    private val running = ConcurrentHashMap<String, Transfer>()

    fun claim(id: String, conn: Conn): Transfer {
        val mine = Transfer(conn)
        val old = running.put(id, mine) ?: return mine
        old.conn.kill()
        if (!old.done.await(30, TimeUnit.SECONDS)) {
            release(id, mine)
            throw IOException("old transfer is stuck")
        }
        return mine
    }

    fun release(id: String, transfer: Transfer) {
        running.remove(id, transfer)
        transfer.done.countDown()
    }

    fun stop(id: String) {
        running[id]?.conn?.kill()
    }

    fun stopAndWait(id: String) {
        val transfer = running[id] ?: return
        transfer.conn.kill()
        transfer.done.await(5, TimeUnit.SECONDS)
    }

    fun stopAll() = running.values.forEach { it.conn.kill() }
}

private class Progress(private val report: (Long) -> Unit) {
    private var last = System.nanoTime() - REPORT_EVERY_NS

    fun at(done: Long, final: Boolean) {
        val now = System.nanoTime()
        if (!final && now - last < REPORT_EVERY_NS) return
        last = now
        report(done)
    }
}

/** Serves one pipe until it closes. `failed` returns after the link has been told. */
internal class Pipe(
    private val conn: Conn,
    private val host: PhoneHost,
    private val transfers: Transfers,
    private val paired: () -> Boolean,
    private val open: (id: String, offset: Long) -> Opened,
    private val failed: (id: String, why: String) -> Unit,
) {
    private val buffer = ByteArray(BUFFER)

    fun serve() {
        conn.send(frame("ready"))
        while (true) {
            conn.timeout = 60_000
            val request = conn.read()
            if (!paired()) return
            val t = request.str("t")
            if (t != "get" && t != "put") continue
            val id = request.id()
            val transfer = transfers.claim(id, conn)
            try {
                if (t == "get") get(id, request.num("offset")) else put(parsePut(id, request))
            } catch (e: FinalFailure) {
                failed(id, e.why)
                throw e
            } finally {
                transfers.release(id, transfer)
            }
        }
    }

    private fun parsePut(id: String, json: org.json.JSONObject): Put {
        val batch = json.optJSONObject("batch")?.let { Batch(it.id(), it.num("n").toInt(), it.num("of").toInt()) }
        return Put(
            id,
            safeName(json.str("name")),
            safeDir(json.optString("dir", "")),
            json.str("mime").take(255),
            json.num("size"),
            json.num("mtime"),
            batch,
        )
    }

    private fun no(why: String) {
        conn.send(frame("no").put("why", why))
    }

    private fun get(id: String, offset: Long) {
        when (val opened = open(id, offset)) {
            is Opened.No -> no(opened.why)
            is Opened.Ready -> opened.source.use { source ->
                val size = source.size
                if (offset > size) return no("gone")
                conn.send(
                    frame("data").put("size", size).put("mtime", source.mtime)
                        .put("name", source.name).put("mime", source.mime).put("offset", offset),
                )
                val progress = Progress { host.sent(id, it, size) }
                var done = offset
                while (done < size) {
                    val read = source.read(buffer)
                    if (read < 0) throw FinalFailure("gone")
                    val count = minOf(read.toLong(), size - done).toInt()
                    conn.writeBody(buffer, count)
                    done += count
                    if (done < size) progress.at(done, false)
                }
                conn.flush()
                progress.at(size, true)
            }
        }
    }

    private fun put(put: Put) {
        when (val answer = host.receive(put)) {
            is Receive.No -> no(answer.why)
            is Receive.Saved -> conn.send(frame("saved").put("where", answer.where))
            is Receive.Go -> {
                var finished = false
                try {
                    if (answer.offset !in 0..put.size) throw FinalFailure("unwritable")
                    conn.send(frame("go").put("offset", answer.offset))
                    body(put, answer.offset, answer.sink)
                    val where = answer.sink.finish()
                    finished = true
                    conn.send(frame("saved").put("where", where))
                } finally {
                    if (!finished) answer.sink.pause()
                }
            }
        }
    }

    private fun body(put: Put, offset: Long, sink: Sink) {
        val progress = Progress { host.received(put.id, it, put.size) }
        var done = offset
        while (done < put.size) {
            val want = minOf(buffer.size.toLong(), put.size - done).toInt()
            var filled = 0
            try {
                while (filled < want) {
                    val read = conn.readBody(buffer, filled, want - filled)
                    if (read < 0) throw EOFException()
                    filled += read
                }
            } finally {
                // Also on a broken connection: what arrived is worth keeping.
                if (filled > 0) sink.write(buffer, filled)
            }
            done += filled
            if (done < put.size) progress.at(done, false)
        }
        progress.at(put.size, true)
    }
}
