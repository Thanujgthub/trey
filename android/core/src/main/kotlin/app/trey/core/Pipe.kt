package app.trey.core

import org.json.JSONObject
import java.io.Closeable
import java.io.EOFException
import java.io.IOException
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

private const val BUFFER = 256 shl 10
private const val REPORT_EVERY_NS = 66_000_000L
private const val HASH_SHA256 = "sha256"
private val SHA256_HEX = Regex("[0-9a-f]{64}")
internal const val DEFAULT_WRITE_TIMEOUT_MS = 30_000L

internal fun isValidSha256Hex(value: String): Boolean = SHA256_HEX.matches(value)

private fun newSha256(): MessageDigest = MessageDigest.getInstance("SHA-256")

/** Tried on one that has begun, like those it is asked for: some providers refuse only then. */
private fun canClone(): Boolean = try {
    newSha256().apply { update(0) }.clone()
    true
} catch (_: CloneNotSupportedException) {
    false
}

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
                val checked = parseHash(request)
                if (checked == null) {
                    no("bad")
                    continue
                }
                val prefixSha256 = when (val raw = request.opt("prefixSha256")) {
                    null, JSONObject.NULL -> null
                    is String -> raw
                    else -> throw BadFrame("prefixSha256")
                }
                val batchId = request.optJSONObject("batch")?.id() ?: batchOf(id)
                val transfer = transfers.claim(id, conn, batchId)
                try {
                    if (checked) getChecked(id, offset, prefixSha256) else get(id, offset)
                } catch (e: FinalFailure) {
                    failed(id, e.why)
                    throw e
                } finally {
                    transfers.release(id, transfer)
                }
            } else {
                val checked = parseHash(request)
                if (checked == null) {
                    no("bad")
                    continue
                }
                val put = parsePut(id, request)
                val transfer = transfers.claim(id, conn, put.batch?.id)
                try {
                    put(put, checked)
                } catch (e: FinalFailure) {
                    failed(id, e.why)
                    throw e
                } finally {
                    transfers.release(id, transfer)
                }
            }
        }
    }

    /** False when `hash` is omitted/null, true for `"sha256"`, null for unsupported values. */
    private fun parseHash(json: JSONObject): Boolean? {
        val raw = json.opt("hash")
        if (raw == null || raw === JSONObject.NULL) return false
        return if (raw == HASH_SHA256) true else null
    }

    private fun parsePut(id: String, json: JSONObject): Put {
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
                    watchdog.guarded { conn.send(dataFrame(source, size, offset)) }
                    val progress = Progress { host.sent(id, it, size) }
                    var done = offset
                    while (done < size) {
                        val read = source.read(buffer)
                        if (read < 0) throw EOFException("source changed")
                        if (read == 0) continue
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

    private fun getChecked(id: String, requestedOffset: Long, prefixSha256: String?) {
        val opened = open(id, 0L)
        if (opened is Opened.No) return no(opened.why)
        var source: Source? = (opened as Opened.Ready).source
        try {
            var current = source!!
            var size = current.size
            var sendOffset = requestedOffset
            var reset = false
            var fullDigest = newSha256()
            var leftoverStart = 0
            var leftoverCount = 0

            if (requestedOffset > size) {
                sendOffset = 0L
                reset = true
            } else if (requestedOffset > 0L) {
                val fallbackPrefix = if (prefixSha256 != null && !canClone()) newSha256() else null
                var prefixDone = 0L
                while (prefixDone < requestedOffset) {
                    stayAwake()
                    val read = current.read(buffer)
                    // Shorter than it was when it was opened.
                    if (read < 0) break
                    if (read == 0) continue
                    val take = minOf(read.toLong(), requestedOffset - prefixDone).toInt()
                    fullDigest.update(buffer, 0, take)
                    fallbackPrefix?.update(buffer, 0, take)
                    prefixDone += take
                    if (read > take) {
                        leftoverStart = take
                        leftoverCount = read - take
                    }
                }
                val same = prefixDone == requestedOffset && (prefixSha256 == null ||
                    (fallbackPrefix?.digest() ?: (fullDigest.clone() as MessageDigest).digest()).hex() == prefixSha256)
                if (!same) {
                    source = null
                    current.close()
                    val reopened = open(id, 0L)
                    if (reopened is Opened.No) return no(reopened.why)
                    current = (reopened as Opened.Ready).source
                    source = current
                    size = current.size
                    sendOffset = 0L
                    reset = true
                    fullDigest = newSha256()
                    leftoverStart = 0
                    leftoverCount = 0
                }
            }

            WriteWatchdog(conn, timer, writeTimeoutMs).use { watchdog ->
                watchdog.guarded { conn.send(dataFrame(current, size, sendOffset, HASH_SHA256, reset)) }
                val progress = Progress { host.sent(id, it, size) }
                var done = sendOffset

                if (leftoverCount > 0 && done < size) {
                    val count = minOf(leftoverCount.toLong(), size - done).toInt()
                    fullDigest.update(buffer, leftoverStart, count)
                    watchdog.guarded { conn.writeBody(buffer, leftoverStart, count) }
                    done += count
                    if (done < size) progress.at(done, false)
                }

                while (done < size) {
                    val read = current.read(buffer)
                    if (read < 0) throw EOFException("source changed")
                    if (read == 0) continue
                    val count = minOf(read.toLong(), size - done).toInt()
                    fullDigest.update(buffer, 0, count)
                    watchdog.guarded { conn.writeBody(buffer, 0, count) }
                    done += count
                    if (done < size) progress.at(done, false)
                }

                val doneMessage = if (current.unchanged()) {
                    progress.at(size, true)
                    doneFrame(fullDigest.digest().hex())
                } else {
                    doneAbortedFrame("changed")
                }
                watchdog.guarded { conn.send(doneMessage) }
            }
        } finally {
            source?.close()
        }
    }

    /** For each piece of a prefix: that can be gigabytes, while nothing goes over the connection. */
    private fun stayAwake() {
        if (conn.isClosed) throw IOException("closed")
        host.busy()
    }

    private fun put(put: Put, checked: Boolean) {
        when (val answer = host.receive(put)) {
            is Receive.No -> no(answer.why)
            is Receive.Saved -> conn.send(frame("saved").put("where", answer.where))
            is Receive.Go -> {
                var current: Receive.Go = answer
                var settled = false
                try {
                    if (current.offset !in 0..put.size) throw FinalFailure("unwritable")
                    var digest = if (checked) newSha256() else null
                    var prefixHex: String? = null
                    if (digest != null && current.offset > 0L) {
                        prefixHex = prefixOf(current, digest)
                        if (prefixHex == null) {
                            settled = true
                            current.sink.discard()
                            when (val retry = host.receive(put)) {
                                is Receive.No -> return no(retry.why)
                                is Receive.Saved -> {
                                    conn.send(frame("saved").put("where", retry.where))
                                    return
                                }
                                is Receive.Go -> {
                                    current = retry
                                    settled = false
                                }
                            }
                            if (current.offset != 0L) return no("unwritable")
                            digest = newSha256()
                        }
                    }
                    conn.send(goFrame(current.offset, prefixHex))
                    body(put, current.offset, current.sink, digest)
                    if (digest != null) {
                        val done = conn.read()
                        if (done.str("t") != "done") throw BadFrame("done")
                        if (done.opt("aborted") == true) {
                            settled = true
                            current.sink.discard()
                            no("gone")
                            return
                        }
                        val expected = done.opt("sha256") as? String
                        if (expected == null || !isValidSha256Hex(expected) || expected != digest.digest().hex()) {
                            settled = true
                            current.sink.discard()
                            no("corrupt")
                            return
                        }
                    }
                    val where = current.sink.finish()
                    settled = true
                    conn.send(frame("saved").put("where", where))
                } finally {
                    if (!settled) current.sink.pause()
                }
            }
        }
    }

    /** Feeds what the phone already holds to [digest] and returns its hash, or null when it cannot be read. */
    private fun prefixOf(held: Receive.Go, digest: MessageDigest): String? {
        val fallback = if (canClone()) null else newSha256()
        var bytes = 0L
        var overflow = false
        val ok = try {
            held.sink.readPrefix(held.offset) { chunk, count ->
                stayAwake()
                if (count < 0 || bytes + count > held.offset) {
                    overflow = true
                } else if (count > 0) {
                    digest.update(chunk, 0, count)
                    fallback?.update(chunk, 0, count)
                    bytes += count
                }
            }
        } catch (_: Throwable) {
            false
        }
        // A sink may have taken this for a file it cannot read. It is fine, and the next pipe continues it.
        if (conn.isClosed) throw IOException("closed")
        if (!ok || overflow || bytes != held.offset) return null
        return (fallback?.digest() ?: (digest.clone() as MessageDigest).digest()).hex()
    }

    private fun body(put: Put, offset: Long, sink: Sink, digest: MessageDigest?) {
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
            digest?.update(buffer, 0, filled)
            done += filled
            if (done < put.size) progress.at(done, false)
        }
        progress.at(put.size, true)
    }
}
