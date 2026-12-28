package app.trey.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.Closeable
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Base64
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

private const val MAX_UNOPENED = 16
private const val MAX_PIPES = 8 // the laptop uses 4; broken ones may linger beside them
private const val SHOTS_PER_FRAME = 10
private const val MAX_PICTURE = 3_000_000
private val PNG = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
private val JPEG = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte())

private fun ByteArray.startsWith(start: ByteArray) = size >= start.size && start.indices.all { this[it] == start[it] }

class PhoneServer(private val host: PhoneHost, private val identity: Identity, private val port: Int = 28739) {
    /** Everything that lives from start() to stop(). */
    private class Run(val server: ServerSocket) {
        val sockets = HashSet<Socket>()
        val unopened = LinkedHashSet<Socket>()
        var pipes = 0
        var discovery: Discovery? = null
        var stopped = false
    }

    /** The one picture that was copied here and may still be fetched. */
    private class Copy(val id: String, val open: (Long) -> Opened, val gone: () -> Unit) {
        var expiry: ScheduledFuture<*>? = null
    }

    private val copyLock = Any()
    private var copied: Copy? = null

    private val context = identity.tlsContext()
    private val timer = timerExecutor()
    private val transfers = Transfers()
    private val pairing = Pairing(host, identity, timer, ::newPeer)
    private val seenTexts = LinkedHashSet<String>()

    // Guards `link` and `reported`, and keeps linkChanged calls in order.
    private val linkLock = Any()

    @Volatile private var link: Link? = null
    @Volatile private var reported = false
    @Volatile private var run: Run? = null

    val boundPort: Int get() = run?.server?.localPort ?: 0
    val connected: Boolean get() = run != null && reported

    var udpEnabled: Boolean = true
        set(value) = synchronized(this) {
            field = value
            run?.let { discovery(it, value) }
        }

    @Synchronized
    fun start() {
        if (run != null) return
        val started = Run(bind())
        run = started
        discovery(started, udpEnabled)
        daemon("trey-accept") { accept(started) }
    }

    @Synchronized
    fun stop() {
        val stopping = run ?: return
        run = null
        discovery(stopping, false)
        synchronized(stopping) {
            stopping.stopped = true
            close(stopping.server)
            stopping.sockets.forEach { close(it) }
        }
        pairing.closeScreen()
        dropCopy()
    }

    /** Kills every connection, the server keeps running. For tests and the fake phone. */
    internal fun cut() {
        val current = run ?: return
        synchronized(current) { current.sockets.forEach { close(it) } }
    }

    /** Closes connections that came in over an address this phone no longer has: nobody answers there any more. */
    fun addressesAre(now: Collection<String>) {
        val current = run ?: return
        synchronized(current) {
            current.sockets
                .filterNot { it.localAddress.isLoopbackAddress || it.localAddress.hostAddress in now }
                .forEach { close(it) }
        }
    }

    fun offer(offer: Offer) {
        link?.post { offerFrame(offer) }
    }

    fun text(text: OutText) {
        link?.send(textFrame(text.id, text.text, "share"))
    }

    /** False when there is no link: what is copied is never queued. */
    fun copy(text: String, secret: Boolean = false): Boolean {
        dropCopy()
        val current = link ?: return false
        current.send(textFrame("c-${UUID.randomUUID()}", text, "copy", secret))
        return true
    }

    /**
     * A copied picture. It is readable until `got`, `failed`, the next copy or for 10 minutes, then [gone] runs.
     * False, and [gone] at once, when there is no link.
     */
    fun offerCopy(offer: Offer, open: (offset: Long) -> Opened, gone: () -> Unit): Boolean {
        dropCopy()
        val current = link
        if (current == null) {
            gone()
            return false
        }
        val new = Copy(offer.id, open, gone)
        synchronized(copyLock) {
            copied = new
            new.expiry = timer.schedule({ dropCopy(offer.id) }, 10, TimeUnit.MINUTES)
        }
        current.post { offerFrame(offer).put("how", "copy") }
        return true
    }

    /** True when [id], or without one anything, was the copy and is gone now. */
    private fun dropCopy(id: String? = null): Boolean {
        val old = synchronized(copyLock) {
            copied?.takeIf { id == null || it.id == id }?.also { copied = null }
        } ?: return false
        old.expiry?.cancel(false)
        old.gone()
        return true
    }

    private fun open(id: String, offset: Long): Opened =
        synchronized(copyLock) { copied?.takeIf { it.id == id } }?.open?.invoke(offset) ?: host.open(id, offset)

    /** False when the laptop does not want codes now. [from] and [app] are cut to 60 characters. */
    fun code(code: String, from: String, app: String): Boolean {
        val current = link?.takeIf { it.wantsCodes } ?: return false
        current.send(
            frame("code").put("id", "c-${UUID.randomUUID()}").put("code", code)
                .put("from", from.take(60)).put("app", app.take(60)),
        )
        return true
    }

    /** Ringing started by the laptop has stopped (on = false). */
    fun ring(on: Boolean) {
        link?.send(frame("ring").put("on", on))
    }

    fun statusChanged() {
        val current = link ?: return
        current.post {
            val status = host.status()
            if (status == current.lastStatus) {
                null
            } else {
                current.lastStatus = status
                statusFrame("status", status, boundPort)
            }
        }
    }

    fun shotsAdded(shots: List<ShotInfo>) {
        val current = link ?: return
        shots.chunked(SHOTS_PER_FRAME).forEach { part -> current.post { frame("shot.new").put("items", shotItems(part)) } }
    }

    fun shotsGone(ids: List<String>) {
        val array = JSONArray()
        ids.forEach { array.put(it) }
        link?.send(frame("shot.gone").put("ids", array))
    }

    fun cancel(id: String) {
        val current = link
        if (current == null) {
            timer.execute { transfers.stop(id) }
            return
        }
        current.send(frame("cancel").put("id", id))
        current.post {
            transfers.stop(id)
            null
        }
    }

    fun failed(id: String, why: String) {
        link?.send(frame("failed").put("id", id).put("why", why))
    }

    fun openPairing() {
        pairing.openScreen()
    }

    fun closePairing() {
        pairing.closeScreen()
    }

    fun answerPairing(yes: Boolean) {
        pairing.answer(yes)
    }

    fun forget() {
        val current = link
        host.forgetPeer()
        dropCopy()
        if (current != null) {
            current.send(frame("forget"))
            current.post {
                current.conn.kill()
                null
            }
            timer.schedule({ current.conn.kill() }, 1, TimeUnit.SECONDS)
        }
        timer.execute { transfers.stopAll() }
    }

    private fun bind(): ServerSocket {
        val ports = if (port == 0) 0..0 else port..minOf(port + 8, 65535)
        var last: IOException? = null
        for (candidate in ports) {
            val server = ServerSocket()
            try {
                server.bind(InetSocketAddress(InetAddress.getByName("0.0.0.0"), candidate), 50)
                return server
            } catch (e: IOException) {
                server.close()
                last = e
            }
        }
        throw last!!
    }

    private fun discovery(current: Run, on: Boolean) {
        if (!on) {
            current.discovery?.close()
            current.discovery = null
        } else if (current.discovery == null) {
            try {
                current.discovery = Discovery(current.server.localPort, { answer(current, it) }, host::log)
            } catch (e: IOException) {
                host.log("udp unavailable: ${e.javaClass.simpleName}")
            }
        }
    }

    private fun answer(current: Run, who: String): JSONObject? {
        val open = pairing.open
        if (!open && host.peer()?.pin?.take(16) != who) return null
        return JSONObject().put("trey", 1).put("id", identity.id).put("name", host.name)
            .put("port", current.server.localPort).put("open", open)
    }

    private fun close(closeable: Closeable) {
        try {
            closeable.close()
        } catch (_: IOException) {
        }
    }

    private fun accept(current: Run) {
        while (!current.server.isClosed) {
            try {
                val socket = current.server.accept()
                synchronized(current) {
                    if (current.stopped) {
                        close(socket)
                    } else {
                        current.sockets.add(socket)
                        current.unopened.add(socket)
                        if (current.unopened.size > MAX_UNOPENED) {
                            val oldest = current.unopened.first()
                            current.unopened.remove(oldest)
                            close(oldest)
                        }
                        daemon("trey-conn") { serve(current, socket) }
                    }
                }
            } catch (e: Throwable) {
                if (current.server.isClosed) break
                host.log("accept: ${e.javaClass.simpleName}")
                Thread.sleep(100)
            }
        }
    }

    private fun serve(current: Run, socket: Socket) {
        val conn = Conn(socket)
        val deadline = timer.schedule({ conn.kill() }, 10, TimeUnit.SECONDS)
        try {
            conn.timeout = 10_000
            conn.handshake(context)
            val hello = conn.read()
            deadline.cancel(false)
            synchronized(current) { current.unopened.remove(socket) }
            if (hello.str("t") != "open") return
            val role = hello.str("as")
            when {
                hello.num("v") != 1L -> refuse(conn, "version")
                role == "pair" -> pairing.serve(conn, hello)
                role != "link" && role != "pipe" -> return
                !pairing.isPaired(conn.peerPin) -> refuse(conn, "unpaired")
                else -> {
                    conn.trusted = true
                    if (role == "link") serveLink(conn) else servePipe(current, conn)
                }
            }
        } catch (e: Throwable) {
            host.log("connection: " + listOfNotNull(e, e.cause).joinToString(" < ") { it.javaClass.simpleName })
        } finally {
            deadline.cancel(false)
            synchronized(current) {
                current.unopened.remove(socket)
                current.sockets.remove(socket)
            }
            conn.close()
        }
    }

    private fun refuse(conn: Conn, why: String) {
        conn.send(frame("refuse").put("why", why))
    }

    private fun servePipe(current: Run, conn: Conn) {
        synchronized(current) {
            if (current.pipes >= MAX_PIPES) return refuse(conn, "busy")
            current.pipes++
        }
        try {
            Pipe(conn, host, transfers, { pairing.isPaired(conn.peerPin) }, ::open, ::failedAndWait).serve()
        } finally {
            synchronized(current) { current.pipes-- }
        }
    }

    /** The laptop must hear `failed` before it sees the pipe close. */
    private fun failedAndWait(id: String, why: String) {
        val current = link ?: return
        val written = CountDownLatch(1)
        failed(id, why)
        current.post {
            written.countDown()
            null
        }
        written.await(2, TimeUnit.SECONDS)
    }

    private fun newPeer(pin: String) {
        link?.takeIf { it.conn.peerPin != pin }?.conn?.kill()
    }

    private fun serveLink(conn: Conn) {
        val mine = Link(conn, host::log)
        synchronized(linkLock) {
            link?.conn?.kill()
            link = mine
        }
        try {
            val status = host.status()
            mine.lastStatus = status
            conn.send(statusFrame("welcome", status, boundPort).put("v", 1).put("name", host.name).put("app", host.app))
            synchronized(linkLock) {
                if (link !== mine) return
                if (!reported) {
                    reported = true
                    host.linkChanged(true)
                }
            }
            // The sender starts only now, so nothing queued meanwhile can overtake `welcome`.
            mine.start()
            host.waitingTexts().forEach { mine.send(textFrame(it.id, it.text, "share")) }
            mine.slow.execute { sendWaiting(mine) }
            conn.timeout = 60_000
            while (handle(mine, conn.read())) Unit
        } finally {
            mine.end()
            synchronized(linkLock) {
                if (link === mine) {
                    link = null
                    if (reported) {
                        reported = false
                        host.linkChanged(false)
                    }
                }
            }
        }
    }

    /** False closes the link. */
    private fun handle(from: Link, message: JSONObject): Boolean {
        when (message.str("t")) {
            "ping" -> from.send(frame("pong"))
            "got" -> message.id().let { if (!dropCopy(it)) host.delivered(it) }
            "failed" -> {
                val id = message.id()
                val why = message.str("why").take(32)
                if (!dropCopy(id)) host.failed(id, why)
            }
            "cancel" -> {
                val id = message.id()
                transfers.stopAndWait(id)
                if (!dropCopy(id)) host.cancelled(id)
            }
            "picture" -> incomingPicture(message)
            "want" -> from.wantsCodes = message.optBoolean("codes")
            "ring" -> host.ring(message.optBoolean("on"))
            "text" -> incomingText(from, message.id(), message.str("text"), message.str("how"), message.optBoolean("secret"))
            "photos" -> {
                val before = if (message.isNull("before")) null else message.num("before")
                val limit = message.num("limit")
                if (limit !in 1..60) throw BadFrame("limit")
                from.slow.execute { sendShots(from, before, limit.toInt()) }
            }
            "forget" -> {
                dropCopy()
                host.forgetPeer()
                transfers.stopAll()
                return false
            }
        }
        return true
    }

    /** Anything that is not a small PNG or JPEG is ignored, the link stays. */
    private fun incomingPicture(message: JSONObject) {
        val data = message.opt("data") as? String ?: return
        if (data.length > (MAX_PICTURE + 2) / 3 * 4) return
        val bytes = try {
            Base64.getDecoder().decode(data)
        } catch (e: IllegalArgumentException) {
            return
        }
        if (bytes.size > MAX_PICTURE) return
        val mime = when {
            bytes.startsWith(PNG) -> "image/png"
            bytes.startsWith(JPEG) -> "image/jpeg"
            else -> return
        }
        host.picture(bytes, mime)
    }

    private fun incomingText(from: Link, id: String, text: String, how: String, secret: Boolean) {
        if (how != "copy" && how != "share") throw BadFrame("how")
        val repeat = synchronized(seenTexts) { id in seenTexts }
        if (!repeat) {
            host.text(id, text, how, secret)
            synchronized(seenTexts) {
                seenTexts.add(id)
                if (seenTexts.size > 500) seenTexts.remove(seenTexts.first())
            }
        }
        if (how == "share") from.send(frame("got").put("id", id))
    }

    private fun sendWaiting(to: Link) {
        try {
            for (offer in host.waitingOffers()) {
                if (to.ended) return
                to.post { offerFrame(offer) }
            }
        } catch (e: Throwable) {
            host.log("offers: ${e.javaClass.simpleName}")
        }
    }

    private fun sendShots(to: Link, before: Long?, limit: Int) {
        val shots = try {
            host.shots(before, limit)
        } catch (e: Throwable) {
            host.log("shots: ${e.javaClass.simpleName}")
            emptyList()
        }
        val parts = shots.chunked(SHOTS_PER_FRAME).ifEmpty { listOf(emptyList()) }
        parts.forEachIndexed { index, part ->
            to.post { frame("shots").put("items", shotItems(part)).put("end", index == parts.lastIndex) }
        }
    }
}
