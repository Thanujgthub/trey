package app.trey.core

import java.io.Closeable
import java.io.EOFException
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

private const val BUFFER = 256 shl 10
private const val REPORT_EVERY_NS = 66_000_000L
internal const val DEFAULT_WRITE_TIMEOUT_MS = 30_000L

internal class Transfer(val conn: Conn, val batchId: String? = null) {
    val done = CountDownLatch(1)
}

/** The running transfers by id. The newest claim on an id wins. */
internal class Transfers {
    private val running = ConcurrentHashMap<String, Transfer>()

    fun claim(id: String, conn: Conn, batchId: String? = null): Transfer {
        val mine = Transfer(conn, batchId)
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

    /** Kills matching item or batch transfers without blocking; returns the transfers that were active. */
    fun stop(id: String): List<Transfer> {
        val matched = ArrayList<Transfer>()
        for ((itemId, transfer) in running) {
            if (itemId == id || transfer.batchId == id) {
                transfer.conn.kill()
                matched.add(transfer)
            }
        }
        return matched
    }

    fun stopAndWait(id: String) {
        val matched = stop(id)
        for (transfer in matched) {
            transfer.done.await(5, TimeUnit.SECONDS)
        }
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

/**
 * Kills [conn] if a single write/flush blocks longer than [timeoutMs] without returning (progress).
 * Hot-loop overhead is two volatile stores per chunk with zero timer rescheduling unless slow.
 */
private class WriteWatchdog(
    private val conn: Conn,
    private val timer: ScheduledExecutorService,
    timeoutMs: Long,
) : Closeable {
    private val timeoutNs = maxOf(1L, TimeUnit.MILLISECONDS.toNanos(timeoutMs))

    @Volatile private var writeStartedNs = 0L
    private var closed = false
    private var future: ScheduledFuture<*>? = null

    init {
        scheduleNext(timeoutNs)
    }

    private fun nonZeroNano(): Long = System.nanoTime().let { if (it == 0L) 1L else it }

    inline fun <T> guarded(block: () -> T): T {
        beforeWrite()
        return try {
            block()
        } finally {
            afterWrite()
        }
    }

    fun beforeWrite() {
        writeStartedNs = nonZeroNano()
    }

    fun afterWrite() {
        writeStartedNs = 0L
    }

    @Synchronized
    private fun scheduleNext(delayNs: Long) {
        if (closed) return
        future = timer.schedule(::check, delayNs, TimeUnit.NANOSECONDS)
    }

    @Synchronized
    private fun check() {
        if (closed) return
        val started = writeStartedNs
        if (started == 0L) {
            scheduleNext(timeoutNs)
            return
        }
        val remaining = timeoutNs - (nonZeroNano() - started)
        if (remaining <= 0L) {
            closed = true
            conn.kill()
        } else {
            scheduleNext(remaining)
        }
    }

    @Synchronized
    override fun close() {
        closed = true
        writeStartedNs = 0L
        future?.cancel(false)
        future = null
    }
}

/** Serves one pipe until it closes. `failed` returns after the link has been told. */
internal class Pipe(
    private val conn: Conn,
    private val host: PhoneHost,
    private val transfers: Transfers,
    private val timer: ScheduledExecutorService,
    private val paired: () -> Boolean,
    private val open: (id: String, offset: Long) -> Opened,
    private val failed: (id: String, why: String) -> Unit,
    private val batchOf: (id: String) -> String? = { null },
    private val writeTimeoutMs: Long = DEFAULT_WRITE_TIMEOUT_MS,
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
            if (t == "get") {
                val offset = request.num("offset")
                val batchId = request.optJSONObject("batch")?.id() ?: batchOf(id)
                val transfer = transfers.claim(id, conn, batchId)
                try {
                    get(id, offset)
                } catch (e: FinalFailure) {
                    failed(id, e.why)
                    throw e
                } finally {
                    transfers.release(id, transfer)
                }
            } else {
                val put = parsePut(id, request)
                val transfer = transfers.claim(id, conn, put.batch?.id)
                try {
                    put(put)
                } catch (e: FinalFailure) {
                    failed(id, e.why)
                    throw e
                } finally {
                    transfers.release(id, transfer)
                }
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
                WriteWatchdog(conn, timer, writeTimeoutMs).use { watchdog ->
                    watchdog.guarded {
                        conn.send(
                            frame("data").put("size", size).put("mtime", source.mtime)
                                .put("name", source.name).put("mime", source.mime).put("offset", offset),
                        )
                    }
                    val progress = Progress { host.sent(id, it, size) }
                    var done = offset
                    while (done < size) {
                        val read = source.read(buffer)
                        if (read < 0) throw FinalFailure("gone")
                        val count = minOf(read.toLong(), size - done).toInt()
                        watchdog.guarded { conn.writeBody(buffer, count) }
                        done += count
                        if (done < size) progress.at(done, false)
                    }
                    watchdog.guarded { conn.flush() }
                    progress.at(size, true)
                }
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
