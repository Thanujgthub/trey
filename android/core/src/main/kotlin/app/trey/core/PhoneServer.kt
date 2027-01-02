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

const val MAX_CLIPBOARD_TEXT_BYTES = 1_048_576
const val MAX_CLIPBOARD_IMAGE_BYTES = 3_000_000
private const val MAX_CLIPBOARD_ENVELOPE_BYTES = 1024

/** Returns true when [text] is non-empty, within 1 MiB UTF-8, and fits inside [MAX_FRAME] when JSON-escaped. */
fun fitsClipboardText(text: String, maxBytes: Int = MAX_CLIPBOARD_TEXT_BYTES): Boolean {
    if (text.isEmpty() || text.length > maxBytes) return false
    val maxJson = MAX_FRAME - MAX_CLIPBOARD_ENVELOPE_BYTES
    var utf8 = 0
    var json = 0
    var i = 0
    while (i < text.length) {
        val c = text[i]
        val code = c.code
        when {
            code < 0x80 -> {
                utf8 += 1
                json += when (c) {
                    '"', '\\', '/', '\b', '\t', '\n', '\u000c', '\r' -> 2
                    else -> if (code < 0x20 || code == 0x7F) 6 else 1
                }
            }
            code < 0x800 -> {
                utf8 += 2
                json += if (code in 0x80..0x9F) 6 else 2
            }
            c.isHighSurrogate() && i + 1 < text.length && text[i + 1].isLowSurrogate() -> {
                utf8 += 4
                json += 4
                i++
            }
            c.isSurrogate() -> {
                utf8 += 3
                json += 6
            }
            else -> {
                utf8 += 3
                json += if (code == 0x2028 || code == 0x2029) 6 else 3
            }
        }
        if (utf8 > maxBytes || json > maxJson) return false
        i++
    }
    return true
}

private const val MAX_UNOPENED = 16
private const val MAX_PIPES = 8 // the laptop uses 4; broken ones may linger beside them
private const val SHOTS_PER_FRAME = 10
private const val MAX_PICTURE = 3_000_000
private const val MAX_INBOX_BYTES = 16 shl 10
private const val MAX_RECENT_CANCELS = 100
private const val MAX_OFFER_BATCHES = 4096
private const val LINK_DEDUPE_NS = 5L * 60L * 1_000_000_000L
private val ALLOWED_QUIET_MS = setOf(0L, 900_000L, 3_600_000L)
private val ALLOWED_LAPTOP_CMDS = setOf("play-pause", "next", "mute", "lock", "sleep")
private val PNG = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
private val JPEG = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte())

private fun ByteArray.startsWith(start: ByteArray) = size >= start.size && start.indices.all { this[it] == start[it] }

class PhoneServer(private val host: PhoneHost, private val identity: Identity, private val port: Int = 28739) {
    /** Everything that lives from start() to stop(). */
    private class Run(val server: ServerSocket) {
        val sockets = HashSet<Socket>()
        val unopened = LinkedHashSet<Socket>()
        val pipeConns = HashSet<Conn>()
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
    private val control = serialExecutor("trey-ctrl")
    private val transfers = Transfers()
    private val pairing = Pairing(host, identity, timer, ::newPeer)
    private val seenTexts = LinkedHashSet<String>()
    private val recentCancels = LinkedHashSet<String>()
    private val offerBatches = LinkedHashMap<String, String>()
    private val openedLinks = HashMap<String, Long>()

    // Guards `link` and `reported`, and keeps linkChanged / peerFeatures / laptopStatus calls in order.
    private val linkLock = Any()

    @Volatile private var link: Link? = null
    @Volatile private var reported = false
    @Volatile private var run: Run? = null

    internal var writeTimeoutMs: Long = DEFAULT_WRITE_TIMEOUT_MS
    internal var nanoClock: () -> Long = System::nanoTime
    internal val udpPort: Int get() = run?.discovery?.boundPort ?: 0
    internal val activePipeCount: Int get() = run?.let { synchronized(it) { it.pipeConns.size } } ?: 0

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
            stopping.pipeConns.clear()
        }
        transfers.stopAll()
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
        rememberBatch(offer)
        link?.post { offerFrame(offer) }
    }

    fun text(text: OutText) {
        link?.send(outTextFrame(text))
    }

    /** False when there is no link: what is copied is never queued. */
    fun copy(text: String, secret: Boolean = false): Boolean {
        dropCopy()
        val current = link ?: return false
        current.sendFast(textFrame("c-${UUID.randomUUID()}", text, "copy", secret))
        return true
    }

    /** Ask the paired laptop to open a validated HTTP(S) URL. */
    fun openLink(url: String): Boolean = openLink("l-${UUID.randomUUID()}", url)

    /** Ask the paired laptop to open a validated HTTP(S) URL under [id]. */
    fun openLink(id: String, url: String): Boolean {
        if (!isValidId(id) || !isValidWebUrl(url)) return false
        val current = link ?: return false
        current.sendFast(frame("link.open").put("id", id).put("url", url))
        return true
    }

    /** Ephemeral incoming/ongoing call state: sent on fastQueue, never stored or logged. */
    fun call(on: Boolean, from: String, app: String, active: Boolean = on) {
        link?.sendFast(
            frame("call")
                .put("on", on)
                .put("active", on || active)
                .put("from", from.take(120))
                .put("app", app.take(60)),
        )
    }

    /** Remote media or lock/sleep command for the laptop (`play-pause`, `next`, `mute`, `lock`, `sleep`). */
    fun laptopCmd(cmd: String) {
        if (cmd !in ALLOWED_LAPTOP_CMDS) return
        link?.sendFast(frame("laptop.cmd").put("do", cmd))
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
        current.sendFast(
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
            val now = host.status() to host.name
            if (now == current.lastStatus) null else tell("status", current, now)
        }
    }

    private fun tell(t: String, to: Link, now: Pair<PhoneStatus, String> = host.status() to host.name): JSONObject {
        to.lastStatus = now
        return statusFrame(t, now.first, boundPort, now.second, host.app)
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
        rememberCancel(id)
        val current = link
        if (current == null) {
            timer.execute { transfers.stop(id) }
            return
        }
        if (current.markCancelSent(id)) {
            current.sendFast(frame("cancel").put("id", id))
        }
        current.postFast {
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
        clearPeerState()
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

    private fun clearPeerState() {
        synchronized(recentCancels) { recentCancels.clear() }
        synchronized(offerBatches) { offerBatches.clear() }
        synchronized(openedLinks) { openedLinks.clear() }
        synchronized(seenTexts) { seenTexts.clear() }
    }

    private fun rememberCancel(id: String) {
        synchronized(recentCancels) {
            recentCancels.remove(id)
            recentCancels.add(id)
            while (recentCancels.size > MAX_RECENT_CANCELS) {
                recentCancels.remove(recentCancels.first())
            }
        }
    }

    private fun replayCancels(to: Link) {
        val cancels = synchronized(recentCancels) { recentCancels.toList() }
        for (id in cancels) {
            if (to.markCancelSent(id)) {
                to.sendFast(frame("cancel").put("id", id))
            }
        }
    }

    private fun rememberBatch(offer: Offer) {
        val batchId = offer.batch?.id ?: return
        synchronized(offerBatches) {
            offerBatches[offer.id] = batchId
            if (offerBatches.size > MAX_OFFER_BATCHES) {
                offerBatches.remove(offerBatches.keys.first())
            }
        }
    }

    private fun forgetBatch(id: String) {
        synchronized(offerBatches) { offerBatches.remove(id) }
    }

    private fun batchOf(id: String): String? = synchronized(offerBatches) { offerBatches[id] }

    private fun outTextFrame(text: OutText): JSONObject {
        val how = if (text.how == "inbox") "inbox" else "share"
        return textFrame(text.id, text.text, how, old = text.old)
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
                    if (role == "link") serveLink(current, conn, hello) else servePipe(current, conn)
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

    private fun takePipes(current: Run): List<Conn> {
        val orphaned = synchronized(current) {
            current.pipeConns.toList().also { current.pipeConns.clear() }
        }
        transfers.stopAll()
        return orphaned
    }

    private fun servePipe(current: Run, conn: Conn) {
        synchronized(current) {
            if (current.stopped) return
            if (current.pipeConns.size >= MAX_PIPES) return refuse(conn, "busy")
            current.pipeConns.add(conn)
        }
        try {
            Pipe(
                conn = conn,
                host = host,
                transfers = transfers,
                timer = timer,
                paired = { pairing.isPaired(conn.peerPin) },
                open = ::open,
                failed = ::failedAndWait,
                batchOf = ::batchOf,
                writeTimeoutMs = writeTimeoutMs,
            ).serve()
        } finally {
            synchronized(current) { current.pipeConns.remove(conn) }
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

    private fun parseFeatures(hello: JSONObject): Set<String> {
        val array = hello.optJSONArray("features") ?: return emptySet()
        val features = LinkedHashSet<String>()
        for (i in 0 until minOf(array.length(), 64)) {
            val item = array.opt(i) as? String ?: continue
            if (item.isNotEmpty() && item.length <= 64) features.add(item)
        }
        return features
    }

    private fun serveLink(current: Run, conn: Conn, hello: JSONObject) {
        val features = parseFeatures(hello)
        val mine = Link(conn, host::log)
        val (old, orphaned) = synchronized(linkLock) {
            val prev = link
            link = mine
            prev to if (prev != null) takePipes(current) else emptyList()
        }
        old?.conn?.kill()
        orphaned.forEach { it.kill() }
        try {
            conn.send(tell("welcome", mine).put("v", 1))
            synchronized(linkLock) {
                if (link !== mine) return
                host.laptopStatus(LaptopStatus())
                host.peerFeatures(features)
                if (!reported) {
                    reported = true
                    host.linkChanged(true)
                }
            }
            // The sender starts only now, so nothing queued meanwhile can overtake `welcome`.
            mine.start()
            replayCancels(mine)
            host.waitingTexts().forEach { mine.send(outTextFrame(it)) }
            mine.slow.execute { sendWaiting(mine) }
            conn.timeout = 60_000
            while (handle(mine, conn.read(), features)) Unit
        } finally {
            mine.end()
            val lostPipes = synchronized(linkLock) {
                if (link === mine) {
                    link = null
                    if (reported) {
                        reported = false
                        host.linkChanged(false)
                    }
                    // Only now: a laptop that is connected and has no features is an old one.
                    host.peerFeatures(emptySet())
                    host.laptopStatus(LaptopStatus())
                    takePipes(current)
                } else {
                    emptyList()
                }
            }
            lostPipes.forEach { it.kill() }
        }
    }

    /** False closes the link. */
    private fun handle(from: Link, message: JSONObject, features: Set<String>): Boolean {
        when (message.str("t")) {
            "ping" -> from.sendFast(frame("pong"))
            "got" -> message.id().let { id ->
                forgetBatch(id)
                if (!dropCopy(id)) host.delivered(id)
            }
            "failed" -> {
                val id = message.id()
                val why = message.str("why").take(32)
                forgetBatch(id)
                if (!dropCopy(id)) host.failed(id, why)
            }
            "cancel" -> {
                val id = message.id()
                val stopped = transfers.stop(id)
                if (!dropCopy(id)) {
                    control.execute {
                        for (transfer in stopped) {
                            transfer.done.await(5, TimeUnit.SECONDS)
                        }
                        try {
                            host.cancelled(id)
                        } catch (e: Throwable) {
                            host.log("cancel: ${e.javaClass.simpleName}")
                        }
                    }
                }
            }
            "picture" -> incomingPicture(message)
            "want" -> from.wantsCodes = message.optBoolean("codes")
            "ring" -> host.ring(message.optBoolean("on"))
            "text" -> incomingText(
                from,
                message.id(),
                message.str("text"),
                message.str("how"),
                message.optBoolean("secret"),
                message.optBoolean("old"),
            )
            "link.open" -> incomingLinkOpen(from, message)
            "quiet.set" -> incomingQuietSet(from, message)
            "clipboard.get" -> {
                val id = message.id()
                if ("clipboard-pull" in features && link === from) {
                    if (host.canPullClipboard() && !host.isQuiet()) {
                        val started = nanoClock()
                        host.readClipboard { text, secret, image ->
                            if (link !== from) return@readClipboard
                            val expired = nanoClock() - started > 1_200_000_000L
                            from.postFast {
                                if (link !== from || from.ended) return@postFast null
                                if (expired) return@postFast frame("clipboard.result").put("id", id).put("secret", false)
                                val validText = text?.takeIf(::fitsClipboardText)
                                if (validText != null) {
                                    val response = frame("clipboard.result")
                                        .put("id", id)
                                        .put("secret", secret)
                                        .put("text", validText)
                                    if (response.toString().toByteArray(Charsets.UTF_8).size <= MAX_FRAME) {
                                        response
                                    } else {
                                        frame("clipboard.result").put("id", id).put("secret", false)
                                    }
                                } else if (!secret && image != null && image.isNotEmpty() && image.size <= MAX_CLIPBOARD_IMAGE_BYTES) {
                                    frame("clipboard.result")
                                        .put("id", id)
                                        .put("secret", false)
                                        .put("data", Base64.getEncoder().encodeToString(image))
                                } else {
                                    frame("clipboard.result").put("id", id).put("secret", false)
                                }
                            }
                        }
                    } else {
                        from.sendFast(frame("clipboard.result").put("id", id).put("secret", false))
                    }
                }
            }
            "capture.ask" -> {
                if (message.has("id")) message.id()
                host.captureAsked(message.optBoolean("scan"))
            }
            "laptop.status" -> incomingLaptopStatus(from, message)
            "photos" -> {
                val before = if (message.isNull("before")) null else message.num("before")
                val limit = message.num("limit")
                if (limit !in 1..60) throw BadFrame("limit")
                from.slow.execute { sendShots(from, before, limit.toInt()) }
            }
            "forget" -> {
                dropCopy()
                clearPeerState()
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
        } catch (_: IllegalArgumentException) {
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

    private fun incomingText(from: Link, id: String, text: String, how: String, secret: Boolean, old: Boolean) {
        if (how != "copy" && how != "share" && how != "inbox") throw BadFrame("how")
        if ((how != "copy" && secret) || (how == "inbox" && text.toByteArray(Charsets.UTF_8).size > MAX_INBOX_BYTES)) {
            from.send(frame("failed").put("id", id).put("why", "bad"))
            return
        }
        val repeat = synchronized(seenTexts) { id in seenTexts }
        if (!repeat) {
            host.text(id, text, how, secret, old)
            synchronized(seenTexts) {
                seenTexts.add(id)
                if (seenTexts.size > 500) seenTexts.remove(seenTexts.first())
            }
        }
        if (how == "share" || how == "inbox") from.send(frame("got").put("id", id))
    }

    private fun incomingLinkOpen(from: Link, message: JSONObject) {
        val id = message.id()
        val url = message.opt("url") as? String
        if (url == null || !isValidWebUrl(url)) {
            from.send(frame("failed").put("id", id).put("why", "bad"))
            return
        }
        val now = nanoClock()
        val duplicate = synchronized(openedLinks) {
            val iter = openedLinks.entries.iterator()
            while (iter.hasNext()) {
                if (now - iter.next().value >= LINK_DEDUPE_NS) iter.remove()
            }
            id in openedLinks
        }
        if (duplicate) {
            from.send(frame("got").put("id", id))
            return
        }
        if (!host.linkOpen(id, url)) {
            from.send(frame("failed").put("id", id).put("why", "bad"))
            return
        }
        synchronized(openedLinks) {
            if (openedLinks.size >= 512) {
                openedLinks.minByOrNull { it.value }?.key?.let(openedLinks::remove)
            }
            openedLinks[id] = now
        }
        from.send(frame("got").put("id", id))
    }

    private fun incomingQuietSet(from: Link, message: JSONObject) {
        val id = message.id()
        val ms = when (val v = message.opt("ms")) {
            is Int -> v.toLong()
            is Long -> v
            else -> -1L
        }
        if (ms !in ALLOWED_QUIET_MS) {
            from.send(frame("failed").put("id", id).put("why", "bad"))
            return
        }
        host.quietSet(ms)
        from.post { tell("status", from) }
        from.send(frame("got").put("id", id))
    }

    private fun incomingLaptopStatus(from: Link, message: JSONObject) {
        val battery = if (message.isNull("battery")) {
            null
        } else {
            (message.opt("battery") as? Number)?.toInt()?.coerceIn(0, 100)
        }
        val status = LaptopStatus(
            battery = battery,
            charging = message.optBoolean("charging"),
            media = message.optBoolean("media"),
            playing = message.optBoolean("playing"),
            title = (message.opt("title") as? String).orEmpty().take(200),
            muted = message.optBoolean("muted"),
            canControl = message.optBoolean("canControl"),
        )
        synchronized(linkLock) {
            if (link === from) host.laptopStatus(status)
        }
    }

    private fun sendWaiting(to: Link) {
        try {
            for (offer in host.waitingOffers()) {
                if (to.ended) return
                rememberBatch(offer)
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
