package app.trey.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

class Trey13CoreTest {
    private val servers = ArrayList<PhoneServer>()

    private open class Host13 : TestHost() {
        @Volatile var advertisedFeatures: List<String> = listOf(
            "link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock",
        )
        @Volatile var quietForMs: Long = 0L
        @Volatile var acceptLinks: Boolean = true
        @Volatile var cancelBlockLatch: CountDownLatch? = null
        @Volatile var pauseBlockLatch: CountDownLatch? = null
        @Volatile var stallReadLatch: CountDownLatch? = null

        val peerFeatureHistory = LinkedBlockingQueue<Set<String>>()
        val laptopStatusHistory = LinkedBlockingQueue<LaptopStatus>()
        val openedUrls = CopyOnWriteArrayList<Pair<String, String>>()
        val captures = LinkedBlockingQueue<Boolean>()
        val receivedTexts13 = LinkedBlockingQueue<String>()

        override fun status() = PhoneStatus(
            battery = battery,
            charging = false,
            photos = true,
            addrs = listOf("192.168.1.2"),
            lacks = lacks,
            features = advertisedFeatures,
            quietForMs = quietForMs,
        )

        override fun text(id: String, text: String, how: String, secret: Boolean, old: Boolean) {
            receivedTexts13.add("$id|$how|$secret|$old|$text")
            super.text(id, text, how, secret)
        }

        override fun linkOpen(id: String, url: String): Boolean {
            if (!acceptLinks) return false
            openedUrls.add(id to url)
            events.add("linkOpen $id $url")
            return true
        }

        override fun readClipboard(reply: (String?, Boolean, ByteArray?) -> Unit) = reply("private", true, null)

        override fun quietSet(ms: Long) {
            quietForMs = ms
            events.add("quietSet $ms")
        }

        override fun captureAsked(scan: Boolean) {
            captures.add(scan)
            events.add("capture $scan")
        }

        override fun laptopStatus(status: LaptopStatus) {
            laptopStatusHistory.add(status)
        }

        override fun peerFeatures(features: Set<String>) {
            peerFeatureHistory.add(features)
        }

        override fun cancelled(id: String) {
            cancelBlockLatch?.await(5, TimeUnit.SECONDS)
            super.cancelled(id)
        }

        @Synchronized
        override fun receive(put: Put): Receive {
            if (put.id.startsWith("p-slow")) {
                val part = parts.getOrPut(put.id) { ByteArrayOutputStream() }
                return Receive.Go(
                    part.size().toLong(),
                    object : Sink {
                        override fun write(buffer: ByteArray, count: Int) {
                            part.write(buffer, 0, count)
                        }
                        override fun finish(): String = "Download/Trey/${put.name}"
                        override fun pause() {
                            pauseBlockLatch?.await(5, TimeUnit.SECONDS)
                            events.add("pause ${put.id}")
                        }
                    },
                )
            }
            return super.receive(put)
        }

        override fun open(id: String, offset: Long): Opened {
            if (id.startsWith("s-huge")) {
                return Opened.Ready(object : Source {
                    private var left = 64L shl 20 // 64 MiB exceeds TCP send/receive buffers so stalled client blocks writeBody
                    override val name = "huge.bin"
                    override val mime = "application/octet-stream"
                    override val size = 64L shl 20
                    override val mtime = 1_798_400_000_000L
                    override fun read(buffer: ByteArray): Int {
                        stallReadLatch?.await(5, TimeUnit.SECONDS)
                        if (left <= 0L) return -1
                        val count = minOf(buffer.size.toLong(), left).toInt()
                        left -= count
                        return count
                    }
                    override fun close() {}
                })
            }
            return super.open(id, offset)
        }
    }

    @Test fun pullReturnsOnlyCorrelatedPrivateText() {
        val host = Host13()
        host.advertisedFeatures = listOf("clipboard-pull")
        val (link, _) = openLink(server(host), host, features = host.advertisedFeatures)
        link.send(msg("clipboard.get", "id" to "pull-1"))
        val response = link.expect("clipboard.result")
        assertEquals("pull-1", response.getString("id"))
        assertEquals("private", response.getString("text"))
        assertTrue(response.getBoolean("secret"))
        assertFalse(response.has("data"))

        host.quietForMs = 60_000L
        link.send(msg("clipboard.get", "id" to "pull-2"))
        val quietResponse = link.expect("clipboard.result")
        assertEquals("pull-2", quietResponse.getString("id"))
        assertFalse(quietResponse.getBoolean("secret"))
        assertFalse(quietResponse.has("text"))
        assertFalse(quietResponse.has("data"))
    }

    @Test fun clipboardPullEnforcesUtf8AndJsonLimitsDropsSecretAndEncodesBase64WithoutStatus() {
        val statusCalls = java.util.concurrent.atomic.AtomicInteger(0)
        val nextReply = java.util.concurrent.atomic.AtomicReference<Triple<String?, Boolean, ByteArray?>>(Triple(null, false, null))
        val host = object : Host13() {
            override fun status(): PhoneStatus {
                statusCalls.incrementAndGet()
                return super.status()
            }
            override fun canPullClipboard(): Boolean = true
            override fun isQuiet(): Boolean = quietForMs > 0L
            override fun readClipboard(reply: (String?, Boolean, ByteArray?) -> Unit) =
                nextReply.get().let { reply(it.first, it.second, it.third) }
        }
        host.advertisedFeatures = listOf("clipboard-pull")
        val (link, _) = openLink(server(host), host, features = host.advertisedFeatures)
        val baselineStatusCalls = statusCalls.get()

        // 1. Multi-byte UTF-8 overflow (400k chars = 1.2M bytes > 1,048,576) drops text and clears secret.
        nextReply.set(Triple("中".repeat(400_000), true, null))
        link.send(msg("clipboard.get", "id" to "pull-utf8"))
        link.expect("clipboard.result").let {
            assertEquals("pull-utf8", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("text"))
            assertFalse(it.has("data"))
        }

        // 2. JSON-escape overflow (800k NUL chars = 800KB UTF-8, > 4MB JSON) drops text and clears secret.
        nextReply.set(Triple("\u0000".repeat(800_000), true, null))
        link.send(msg("clipboard.get", "id" to "pull-json"))
        link.expect("clipboard.result").let {
            assertEquals("pull-json", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("text"))
            assertFalse(it.has("data"))
        }

        // 3. Empty text with secret=true does not emit secret=true.
        nextReply.set(Triple("", true, null))
        link.send(msg("clipboard.get", "id" to "pull-empty"))
        link.expect("clipboard.result").let {
            assertEquals("pull-empty", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("text"))
            assertFalse(it.has("data"))
        }

        // 4. Image bytes are Base64-encoded on trey-send with secret=false.
        val samplePng = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4)
        nextReply.set(Triple(null, false, samplePng))
        link.send(msg("clipboard.get", "id" to "pull-img"))
        link.expect("clipboard.result").let {
            assertEquals("pull-img", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("text"))
            assertTrue(samplePng.contentEquals(java.util.Base64.getDecoder().decode(it.getString("data"))))
        }

        // 5. Empty image bytes and secret=true images are dropped without emitting data or secret=true.
        nextReply.set(Triple(null, false, ByteArray(0)))
        link.send(msg("clipboard.get", "id" to "pull-empty-img"))
        link.expect("clipboard.result").let {
            assertEquals("pull-empty-img", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("data"))
        }
        nextReply.set(Triple(null, true, samplePng))
        link.send(msg("clipboard.get", "id" to "pull-secret-img"))
        link.expect("clipboard.result").let {
            assertEquals("pull-secret-img", it.getString("id"))
            assertFalse(it.getBoolean("secret"))
            assertFalse(it.has("data"))
        }

        // 6. None of the clipboard.get calls invoked host.status().
        assertEquals(baselineStatusCalls, statusCalls.get())

        // 7. Boundary checks on fitsClipboardText().
        assertTrue(fitsClipboardText("a".repeat(MAX_CLIPBOARD_TEXT_BYTES)))
        assertFalse(fitsClipboardText("a".repeat(MAX_CLIPBOARD_TEXT_BYTES + 1)))
        assertTrue(fitsClipboardText("\uD83D\uDE00".repeat(262_144)))
        assertFalse(fitsClipboardText("\uD83D\uDE00".repeat(262_145)))
        assertTrue(fitsClipboardText("\u0000".repeat(698_880)))
        assertFalse(fitsClipboardText("\u0000".repeat(698_881)))
        assertTrue(fitsClipboardText("\u2028".repeat(349_525)))
        assertFalse(fitsClipboardText("\u2028".repeat(349_526)))
    }

    @Test fun lateClipboardPullStillSendsEmptyResultForId() {
        val clock = AtomicLong(1_000_000_000L)
        val host = object : Host13() {
            override fun canPullClipboard(): Boolean = true
            override fun isQuiet(): Boolean = false
            override fun readClipboard(reply: (String?, Boolean, ByteArray?) -> Unit) {
                clock.addAndGet(1_200_000_001L)
                reply("late secret", true, null)
            }
        }
        host.advertisedFeatures = listOf("clipboard-pull")
        val srv = server(host)
        srv.nanoClock = clock::get
        val (link, _) = openLink(srv, host, features = host.advertisedFeatures)
        link.send(msg("clipboard.get", "id" to "pull-late"))
        val response = link.expect("clipboard.result")
        assertEquals("pull-late", response.getString("id"))
        assertFalse(response.getBoolean("secret"))
        assertFalse(response.has("text"))
        assertFalse(response.has("data"))
    }

    private fun server(host: Host13 = Host13(), port: Int = 0): PhoneServer =
        PhoneServer(host, phoneIdentity, port).also {
            servers.add(it)
            it.start()
        }

    @After
    fun tearDown() = servers.forEach { it.stop() }

    private fun openLink(server: PhoneServer, host: Host13, features: List<String>? = null): Pair<Wire, JSONObject> {
        val wire = Wire(server.boundPort)
        val welcome = if (features != null) {
            wire.open("link", "features" to JSONArray(features))
        } else {
            wire.open("link")
        }
        assertEquals("welcome", welcome.getString("t"))
        host.expect("link true")
        return wire to welcome
    }

    private fun openPipe(server: PhoneServer): Wire {
        val wire = Wire(server.boundPort)
        assertEquals("ready", wire.open("pipe").getString("t"))
        return wire
    }

    @Test
    fun fastQueueDrainsStrictlyBeforeSlowQueue() {
        val dummySocket = java.net.Socket()
        val link = Link(Conn(dummySocket)) {}

        // Enqueue slow frames (shots, offer, status, share text) BEFORE fast frames, without starting the consumer thread.
        link.send(frame("shots").put("seq", "slow-1"))
        link.send(frame("offer").put("seq", "slow-2"))
        link.send(textFrame("t-share", "shared", "share"))

        // Enqueue every required fastQueue frame type.
        link.send(frame("pong").put("seq", "fast-1"))
        link.send(frame("code").put("seq", "fast-2"))
        link.send(frame("call").put("seq", "fast-3"))
        link.send(frame("cancel").put("seq", "fast-4"))
        link.send(frame("link.open").put("seq", "fast-5"))
        link.send(frame("quiet.set").put("seq", "fast-6"))
        link.send(frame("capture.ask").put("seq", "fast-7"))
        link.send(textFrame("c-copy", "copied", "copy").put("seq", "fast-8"))
        link.send(frame("laptop.cmd").put("do", "mute").put("seq", "fast-9"))

        val drained = ArrayList<String>()
        while (true) {
            val next = link.pollNext() ?: break
            val json = next()!!
            drained.add(json.optString("seq").ifEmpty { "${json.getString("t")}:${json.optString("how")}" })
        }

        assertEquals(
            listOf(
                "fast-1", "fast-2", "fast-3", "fast-4", "fast-5", "fast-6", "fast-7", "fast-8", "fast-9",
                "slow-1", "slow-2", "text:share",
            ),
            drained,
        )
        dummySocket.close()
    }

    @Test
    fun orphanedPipesAreCleanedUpOnLinkDropAndReplacementSoMaxPipesNeverExhausts() {
        val host = Host13()
        val server = server(host)
        val (link1, _) = openLink(server, host)

        // Open all 8 MAX_PIPES slots (mix of idle pipes and an active transfer pipe).
        val pipesRound1 = List(8) { openPipe(server) }
        pipesRound1[0].send(msg("put", "id" to "p-orphan", "name" to "x.bin", "dir" to "", "mime" to "x/y", "size" to 100_000, "mtime" to 1))
        assertEquals("go", pipesRound1[0].expect("go").getString("t"))

        // A 9th pipe while all 8 are live is refused with "busy".
        Wire(server.boundPort).use { ninth ->
            val reply = ninth.open("pipe")
            assertEquals("refuse", reply.getString("t"))
            assertEquals("busy", reply.getString("why"))
        }

        // Drop the link: all 8 orphaned/idle pipes must be closed immediately!
        link1.close()
        host.expect("link false")
        host.expect("pause p-orphan")
        for (p in pipesRound1) assertTrue(p.closed())
        assertEquals(0, server.activePipeCount)

        // Reconnect and open 8 pipes again — none are refused!
        val (link2, _) = openLink(server, host)
        val pipesRound2 = List(8) { openPipe(server) }

        // Now simulate half-open link replacement (new link replaces live link2 without link2 closing first).
        val link3 = Wire(server.boundPort)
        assertEquals("welcome", link3.open("link").getString("t"))
        for (p in pipesRound2) assertTrue(p.closed())

        // All 8 pipe slots are immediately available for link3, and a pipe opened on link3 stays alive!
        val pipesRound3 = List(8) { openPipe(server) }
        Thread.sleep(50)
        assertEquals(8, server.activePipeCount)
        pipesRound3.forEach { it.close() }
        link3.close()
    }

    @Test
    fun writeProgressWatchdogKillsStalledPipeDownload() {
        val host = Host13()
        val server = server(host)
        server.writeTimeoutMs = 150L

        // Open pipe and start a 64 MiB download, but stop reading on the client side so writeBody blocks.
        Wire(server.boundPort).use { stalledPipe ->
            assertEquals("ready", stalledPipe.open("pipe").getString("t"))
            stalledPipe.send(msg("get", "id" to "s-huge", "offset" to 0))
            assertEquals("data", stalledPipe.expect("data").getString("t"))

            val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5)
            while (server.activePipeCount > 0 && System.nanoTime() < deadline) {
                Thread.sleep(25)
            }
            assertEquals("stalled pipe must be killed by write watchdog", 0, server.activePipeCount)
        }
    }

    @Test
    fun batchCancelStopsMatchingPutAndGetItemsAndLeavesUnrelatedTransfersAlive() {
        val host = Host13()
        val server = server(host)
        val (link, _) = openLink(server, host)

        // 1. Test batch cancel on incoming PUT transfers (two in batch b-77, one in batch b-other).
        val p1 = openPipe(server)
        val p2 = openPipe(server)
        val pOther = openPipe(server)
        fun batchPut(id: String, batchId: String, n: Int) = msg(
            "put", "id" to id, "name" to "$id.bin", "dir" to "", "mime" to "x/y", "size" to 50_000, "mtime" to 1,
            "batch" to JSONObject().put("id", batchId).put("n", n).put("of", 2),
        )
        p1.send(batchPut("p-b1", "b-77", 1))
        p2.send(batchPut("p-b2", "b-77", 2))
        pOther.send(batchPut("p-keep", "b-other", 1))
        p1.expect("go")
        p2.expect("go")
        pOther.expect("go")

        link.send(msg("cancel", "id" to "b-77"))
        assertTrue(p1.closed())
        assertTrue(p2.closed())
        host.expect("cancelled b-77")

        // Unrelated batch transfer is untouched and finishes cleanly!
        pOther.output.write(ByteArray(50_000))
        pOther.output.flush()
        assertEquals("saved", pOther.expect("saved").getString("t"))
        pOther.close()

        // 2. Test batch cancel on outgoing GET transfer via offered batch metadata.
        val readHold = CountDownLatch(1)
        host.stallReadLatch = readHold
        server.offer(Offer("s-huge-1", "huge.bin", "application/octet-stream", 64L shl 20, 1L, batch = Batch("b-out", 1, 3)))
        assertEquals("offer", link.expect("offer").getString("t"))

        val getPipe = openPipe(server)
        getPipe.send(msg("get", "id" to "s-huge-1", "offset" to 0))
        assertEquals("data", getPipe.expect("data").getString("t"))

        server.cancel("b-out")
        assertEquals("b-out", link.expect("cancel").getString("id"))
        readHold.countDown()
        val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(3)
        while (server.activePipeCount > 0 && System.nanoTime() < deadline) Thread.sleep(20)
        assertEquals(0, server.activePipeCount)
        getPipe.close()
        link.close()
    }

    @Test
    fun cancelHandlingNeverStarvesLinkPingReads() {
        val host = Host13()
        val unblockCancel = CountDownLatch(1)
        val unblockPause = CountDownLatch(1)
        host.cancelBlockLatch = unblockCancel
        host.pauseBlockLatch = unblockPause

        val server = server(host)
        val (link, _) = openLink(server, host)
        val pipe = openPipe(server)
        pipe.send(msg("put", "id" to "p-slow-1", "name" to "s.bin", "dir" to "", "mime" to "x/y", "size" to 10_000, "mtime" to 1))
        pipe.expect("go")

        try {
            // Send cancel (whose Sink.pause and host.cancelled both block!), immediately followed by ping.
            val startNs = System.nanoTime()
            link.send(msg("cancel", "id" to "p-slow-1"))
            link.send(msg("ping"))
            link.expect("pong")
            val elapsedMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs)
            assertTrue("ping must not be starved by cancel (took ${elapsedMs}ms)", elapsedMs < 1_000)
        } finally {
            unblockPause.countDown()
            unblockCancel.countDown()
        }
        host.expect("cancelled p-slow-1")
        link.close()
    }

    @Test
    fun storedCancelsReplayAfterEveryWelcomeIncludingHalfOpenLinkReplacement() {
        val host = Host13()
        val server = server(host)
        val (link1, _) = openLink(server, host)

        server.cancel("s-cancel-1")
        server.cancel("b-cancel-2")
        assertEquals("s-cancel-1", link1.expect("cancel").getString("id"))
        assertEquals("b-cancel-2", link1.expect("cancel").getString("id"))

        // Replace live link1 without closing link1 first (reported == true throughout!).
        val link2 = Wire(server.boundPort)
        assertEquals("welcome", link2.open("link").getString("t"))
        assertEquals("s-cancel-1", link2.expect("cancel").getString("id"))
        assertEquals("b-cancel-2", link2.expect("cancel").getString("id"))

        // Full disconnect + reconnect also replays stored cancels.
        link2.close()
        host.expect("link false")
        val (link3, _) = openLink(server, host)
        assertEquals("s-cancel-1", link3.expect("cancel").getString("id"))
        assertEquals("b-cancel-2", link3.expect("cancel").getString("id"))
        link3.close()
    }

    @Test
    fun discoveryValidatesTreyBeforeRateLimitAllows20PerSecondAndFallsBackPorts() {
        val host = Host13()
        val server = PhoneServer(host, phoneIdentity, 0).also {
            it.udpEnabled = false
            servers.add(it)
            it.start()
        }
        // Occupy the exact UDP port matching TCP boundPort so Discovery must fall back across 28739..28747.
        val blocker = DatagramSocket(InetSocketAddress(InetAddress.getByName("0.0.0.0"), server.boundPort))
        try {
            server.udpEnabled = true
            assertTrue("expected fallback UDP port in 28739..28747, got ${server.udpPort}", server.udpPort in 28739..28747)

            DatagramSocket().use { client ->
                client.soTimeout = 1000
                val target = InetAddress.getByName("127.0.0.1")
                val udpPort = server.udpPort

                // Send 30 non-Trey UDP packets first: they MUST NOT consume any rate-limit budget!
                repeat(15) {
                    val noise = """{"other":1,"who":"${laptopIdentity.id}"}""".toByteArray()
                    client.send(DatagramPacket(noise, noise.size, target, udpPort))
                    val badJson = "not-json-broadcast".toByteArray()
                    client.send(DatagramPacket(badJson, badJson.size, target, udpPort))
                }

                // Now send 20 valid Trey probes in the same 1s window: all 20 should be answered (raised from 5/s to 20/s)!
                val ask = JSONObject().put("trey", 1).put("who", laptopIdentity.id).toString().toByteArray()
                var replies = 0
                repeat(20) {
                    client.send(DatagramPacket(ask, ask.size, target, udpPort))
                    val buf = DatagramPacket(ByteArray(512), 512)
                    val got = runCatching {
                        client.receive(buf)
                        JSONObject(String(buf.data, 0, buf.length))
                    }.getOrNull()
                    if (got != null) {
                        assertEquals(server.boundPort, got.getInt("port"))
                        replies++
                    }
                }
                assertEquals(20, replies)
            }
        } finally {
            blocker.close()
        }
    }

    @Test
    fun wireFrames13FeaturesLinkOpenInboxQuietCaptureCallAndLaptopControl() {
        val host = Host13()
        host.quietForMs = 0L
        val clock = AtomicLong(1_000_000_000L)
        val server = server(host)
        server.nanoClock = clock::get

        val laptopFeatures = listOf("link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock")
        val (link, welcome) = openLink(server, host, features = laptopFeatures)

        // 1. welcome includes features and quietForMs, and host received peerFeatures.
        assertEquals(0L, welcome.getLong("quietForMs"))
        val welcomeFeatures = welcome.getJSONArray("features").let { arr -> List(arr.length()) { arr.getString(it) } }
        assertEquals(host.advertisedFeatures + "transfer-sha256", welcomeFeatures)
        assertEquals(laptopFeatures.toSet(), host.peerFeatureHistory.poll(5, TimeUnit.SECONDS))
        assertEquals(LaptopStatus(), host.laptopStatusHistory.poll(5, TimeUnit.SECONDS))

        // 2. Incoming & outgoing link.open with validation and 5-minute ID dedupe.
        link.send(msg("link.open", "id" to "l-bad-1", "url" to "javascript:alert(1)"))
        link.expect("failed").let {
            assertEquals("l-bad-1", it.getString("id"))
            assertEquals("bad", it.getString("why"))
        }
        assertTrue(host.openedUrls.isEmpty())

        link.send(msg("link.open", "id" to "l-ok-1", "url" to "https://trey.app/docs"))
        assertEquals("l-ok-1", link.expect("got").getString("id"))
        assertEquals("linkOpen l-ok-1 https://trey.app/docs", host.next())
        assertEquals(1, host.openedUrls.size)

        // Duplicate within 5 minutes -> acked with got without invoking host.linkOpen again.
        clock.addAndGet(TimeUnit.MINUTES.toNanos(4))
        link.send(msg("link.open", "id" to "l-ok-1", "url" to "https://trey.app/docs"))
        assertEquals("l-ok-1", link.expect("got").getString("id"))
        assertEquals(1, host.openedUrls.size)

        // After > 5 minutes -> dedupe entry expired, allowed again.
        clock.addAndGet(TimeUnit.MINUTES.toNanos(2))
        link.send(msg("link.open", "id" to "l-ok-1", "url" to "https://trey.app/docs"))
        assertEquals("l-ok-1", link.expect("got").getString("id"))
        assertEquals("linkOpen l-ok-1 https://trey.app/docs", host.next())
        assertEquals(2, host.openedUrls.size)

        // Outgoing openLink validates URL and sends link.open.
        assertFalse(server.openLink("l-out-bad", "ftp://trey.app"))
        assertTrue(server.openLink("l-out-1", "https://example.com/hello"))
        link.expect("link.open").let {
            assertEquals("l-out-1", it.getString("id"))
            assertEquals("https://example.com/hello", it.getString("url"))
        }

        // 3. Incoming & outgoing how:"inbox" (<= 16 KiB) and old:true text frames.
        link.send(msg("text", "id" to "t-inbox-1", "text" to "buy milk", "how" to "inbox"))
        assertEquals("t-inbox-1", link.expect("got").getString("id"))
        assertEquals("t-inbox-1|inbox|false|false|buy milk", host.receivedTexts13.poll(5, TimeUnit.SECONDS))
        host.expect("text t-inbox-1 buy milk inbox")

        val tooBigNote = "x".repeat(16_385)
        link.send(msg("text", "id" to "t-inbox-big", "text" to tooBigNote, "how" to "inbox"))
        link.expect("failed").let {
            assertEquals("t-inbox-big", it.getString("id"))
            assertEquals("bad", it.getString("why"))
        }

        link.send(msg("text", "id" to "t-old-1", "text" to "stale share", "how" to "share", "old" to true))
        assertEquals("t-old-1", link.expect("got").getString("id"))
        assertEquals("t-old-1|share|false|true|stale share", host.receivedTexts13.poll(5, TimeUnit.SECONDS))
        host.expect("text t-old-1 stale share share")

        server.text(OutText("t-out-inbox", "phone note", how = "inbox"))
        link.expect("text").let {
            assertEquals("t-out-inbox", it.getString("id"))
            assertEquals("inbox", it.getString("how"))
            assertFalse(it.has("old"))
        }
        server.text(OutText("t-out-old", "replayed share", how = "share", old = true))
        link.expect("text").let {
            assertEquals("t-out-old", it.getString("id"))
            assertEquals("share", it.getString("how"))
            assertTrue(it.getBoolean("old"))
        }

        // 4. Offer.how and Offer.paste.
        server.offer(Offer("s-cap-1", "scan.pdf", "application/pdf", 123L, 456L, how = "capture", paste = true))
        link.expect("offer").let {
            assertEquals("s-cap-1", it.getString("id"))
            assertEquals("capture", it.getString("how"))
            assertTrue(it.getBoolean("paste"))
        }

        // 5. quiet.set updates host, pushes updated status with quietForMs, and replies got.
        link.send(msg("quiet.set", "id" to "q-bad", "ms" to 12345))
        assertEquals("bad", link.expect("failed").getString("why"))

        for (ms in listOf(900_000L, 3_600_000L, 0L)) {
            val qid = "q-$ms"
            link.send(msg("quiet.set", "id" to qid, "ms" to ms))
            assertEquals("quietSet $ms", host.next())
            assertEquals(ms, link.expect("status").getLong("quietForMs"))
            assertEquals(qid, link.expect("got").getString("id"))
        }

        // 6. capture.ask (photo and document scan).
        link.send(msg("capture.ask", "id" to "cap-1", "scan" to false))
        assertEquals(false, host.captures.poll(5, TimeUnit.SECONDS))
        assertEquals("capture false", host.next())
        link.send(msg("capture.ask", "id" to "cap-2", "scan" to true))
        assertEquals(true, host.captures.poll(5, TimeUnit.SECONDS))
        assertEquals("capture true", host.next())

        // 7. Outgoing ephemeral call state (including ongoing answered call with on=false, active=true).
        server.call(on = true, from = "A".repeat(150), app = "P".repeat(80))
        link.expect("call").let {
            assertTrue(it.getBoolean("on"))
            assertTrue(it.getBoolean("active"))
            assertEquals(120, it.getString("from").length)
            assertEquals(60, it.getString("app").length)
        }
        server.call(on = false, from = "", app = "Phone", active = true)
        link.expect("call").let {
            assertFalse(it.getBoolean("on"))
            assertTrue(it.getBoolean("active"))
        }
        server.call(on = false, from = "", app = "Phone", active = false)
        link.expect("call").let {
            assertFalse(it.getBoolean("on"))
            assertFalse(it.getBoolean("active"))
        }

        // 8. Incoming laptop.status & outgoing laptop.cmd, plus reset on link close.
        link.send(
            msg(
                "laptop.status",
                "battery" to 84,
                "charging" to true,
                "media" to true,
                "playing" to true,
                "title" to "Song Title",
                "muted" to false,
                "canControl" to true,
            ),
        )
        assertEquals(
            LaptopStatus(
                battery = 84,
                charging = true,
                media = true,
                playing = true,
                title = "Song Title",
                muted = false,
                canControl = true,
            ),
            host.laptopStatusHistory.poll(5, TimeUnit.SECONDS),
        )

        server.laptopCmd("invalid-cmd") // ignored
        for (cmd in listOf("play-pause", "next", "mute", "lock", "sleep")) {
            server.laptopCmd(cmd)
            assertEquals(cmd, link.expect("laptop.cmd").getString("do"))
        }

        // Closing the link resets peerFeatures and laptopStatus!
        link.close()
        host.expect("link false")
        assertEquals(emptySet<String>(), host.peerFeatureHistory.poll(5, TimeUnit.SECONDS))
        assertEquals(LaptopStatus(), host.laptopStatusHistory.poll(5, TimeUnit.SECONDS))
    }
}
