package app.trey.core

import app.trey.core.fake.FakeHost
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.concurrent.atomic.AtomicInteger
import kotlin.random.Random

private const val EMPTY_SHA256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"

class Trey14CoreTest {
    private val servers = ArrayList<PhoneServer>()
    private val largeData = Random(14).nextBytes(1_200_000)
    private val smallData = Random(42).nextBytes(10_000)

    private class Host14 : TestHost() {
        @Volatile var advertisedFeatures: List<String> = emptyList()
        @Volatile var sourceUnchanged: Boolean = true
        @Volatile var allowReadPrefix: Boolean = true
        @Volatile var readPrefixChunkSize: Int = 4096
        @Volatile override var name = "Test phone"
        @Volatile var quietForMs = 0L

        /** While above 0, files and held parts opened from then on are read this slowly, 10 bytes at a time. */
        @Volatile var slowMs = 0L
        val busy = AtomicInteger()

        /** What the next file opened says its size is: it was cut short right after. */
        @Volatile var sizeBefore: Int? = null

        override fun busy() {
            busy.incrementAndGet()
        }

        override fun quietSet(ms: Long) {
            quietForMs = ms
        }

        override fun status() = PhoneStatus(
            battery = battery,
            charging = false,
            photos = true,
            addrs = listOf("192.168.1.2"),
            lacks = lacks,
            features = advertisedFeatures,
            quietForMs = quietForMs,
        )

        override fun open(id: String, offset: Long): Opened {
            val data = files[id] ?: return Opened.No("gone")
            val told = sizeBefore ?: data.size
            sizeBefore = null
            val slow = slowMs
            return Opened.Ready(object : Source {
                private var at = offset.toInt()
                override val name = "file.bin"
                override val mime = "application/octet-stream"
                override val size = told.toLong()
                override val mtime = 1_798_400_000_000L

                override fun read(buffer: ByteArray): Int {
                    if (at >= data.size) return -1
                    if (slow > 0) Thread.sleep(slow)
                    val count = minOf(if (slow > 0) 10 else buffer.size, data.size - at)
                    System.arraycopy(data, at, buffer, 0, count)
                    at += count
                    return count
                }

                override fun unchanged(): Boolean = sourceUnchanged

                override fun close() {}
            })
        }

        @Synchronized
        override fun receive(put: Put): Receive {
            done[put.id]?.let { return Receive.Saved("done/${put.id}") }
            if (put.id == "p-full") return Receive.No("full")
            val part = parts.getOrPut(put.id) { ByteArrayOutputStream() }
            val slow = slowMs
            return Receive.Go(
                part.size().toLong(),
                object : Sink {
                    override fun write(buffer: ByteArray, count: Int) {
                        if (put.id == "p-broken-disk") throw FinalFailure("full")
                        part.write(buffer, 0, count)
                    }

                    override fun finish(): String {
                        done[put.id] = part.toByteArray()
                        parts.remove(put.id)
                        events.add("finish ${put.id}")
                        return "Download/Trey/${put.name}"
                    }

                    override fun pause() {
                        events.add("pause ${put.id}")
                    }

                    override fun readPrefix(offset: Long, onChunk: (ByteArray, Int) -> Unit): Boolean {
                        if (!allowReadPrefix) return false
                        val bytes = part.toByteArray()
                        if (bytes.size.toLong() < offset) return false
                        var at = 0
                        val limit = offset.toInt()
                        while (at < limit) {
                            if (slow > 0) Thread.sleep(slow)
                            val count = minOf(if (slow > 0) 10 else readPrefixChunkSize, limit - at)
                            onChunk(bytes.copyOfRange(at, at + count), count)
                            at += count
                        }
                        return true
                    }

                    override fun discard() {
                        parts.remove(put.id)
                        events.add("discard ${put.id}")
                    }
                },
            )
        }
    }

    private fun server(host: Host14 = Host14()): PhoneServer =
        PhoneServer(host, phoneIdentity, 0).also {
            servers.add(it)
            it.start()
        }

    @After
    fun tearDown() = servers.forEach { it.stop() }

    private fun openPipe(server: PhoneServer): Wire {
        val wire = Wire(server.boundPort)
        assertEquals("ready", wire.open("pipe").getString("t"))
        return wire
    }

    private fun putChecked(id: String, size: Int, name: String = "a.bin") = msg(
        "put",
        "id" to id,
        "name" to name,
        "dir" to "",
        "mime" to "application/octet-stream",
        "size" to size,
        "mtime" to 1_798_400_000_000L,
        "hash" to "sha256",
    )

    private fun putV13(id: String, size: Int, name: String = "a.bin") = msg(
        "put",
        "id" to id,
        "name" to name,
        "dir" to "",
        "mime" to "application/octet-stream",
        "size" to size,
        "mtime" to 1_798_400_000_000L,
    )

    private fun sha256Hex(bytes: ByteArray): String = sha256(bytes).hex()

    @Test
    fun welcomeFeaturesAdvertisesTransferSha256WithoutDuplicates() {
        val host = Host14()
        val server = server(host)

        // 1. Even when host advertises no extra features, core advertises "transfer-sha256".
        Wire(server.boundPort).use { link ->
            val welcome = link.open("link", "features" to JSONArray(listOf("transfer-sha256")))
            assertEquals("welcome", welcome.getString("t"))
            val features = welcome.getJSONArray("features").let { arr -> List(arr.length()) { arr.getString(it) } }
            assertEquals(listOf("transfer-sha256"), features)
        }
        host.expect("link true")
        host.expect("link false")

        // 2. When host already includes "transfer-sha256", it is not duplicated.
        host.advertisedFeatures = listOf("link-open", "transfer-sha256", "media-lock")
        Wire(server.boundPort).use { link ->
            val welcome = link.open("link")
            val features = welcome.getJSONArray("features").let { arr -> List(arr.length()) { arr.getString(it) } }
            assertEquals(listOf("link-open", "transfer-sha256", "media-lock"), features)
        }
    }

    @Test
    fun statusFramesCarryNameAndAppLikeWelcome() {
        val host = Host14()
        val server = server(host)
        fun check(frame: JSONObject, name: String) {
            assertEquals(name, frame.getString("name"))
            assertEquals("1.0.0", frame.getString("app"))
        }

        Wire(server.boundPort).use { link ->
            val welcome = link.open("link")
            check(welcome, "Test phone")
            assertEquals(1, welcome.getInt("v"))

            host.battery = 51
            server.statusChanged()
            val status = link.expect("status")
            check(status, "Test phone")
            assertEquals(51, status.getInt("battery"))
            assertFalse(status.has("v"))

            // Nothing changed: no frame. A new name alone is a change.
            server.statusChanged()
            host.name = "Renamed phone"
            server.statusChanged()
            check(link.expect("status"), "Renamed phone")

            // Its answer waits behind the changes above. One still queued would see the new quiet time and tell it twice.
            link.send(msg("quiet.set", "id" to "q-0", "ms" to 1))
            assertEquals("bad", link.expect("failed").getString("why"))

            link.send(msg("quiet.set", "id" to "q-1", "ms" to 900_000))
            val quiet = link.expect("status")
            check(quiet, "Renamed phone")
            assertEquals(900_000L, quiet.getLong("quietForMs"))
            assertEquals("q-1", link.expect("got").getString("id"))
        }
    }

    private fun awaitBusy(host: Host14) {
        val until = System.nanoTime() + 10_000_000_000L
        while (host.busy.get() < 3) {
            assertTrue("the prefix is not read", System.nanoTime() < until)
            Thread.sleep(5)
        }
    }

    private fun assertQuick(since: Long) {
        val ms = (System.nanoTime() - since) / 1_000_000
        assertTrue("took $ms ms", ms < 4_000)
    }

    // Read to its end, a slow prefix here takes 12 s and more.

    @Test
    fun newerPutInterruptsSlowPrefixAndKeepsThePart() {
        val host = Host14()
        val server = server(host)
        val held = 6_000
        openPipe(server).use { first ->
            first.send(putChecked("p-slow", smallData.size))
            first.expect("go")
            first.output.write(smallData, 0, held)
            first.output.flush()
        }
        host.expect("pause p-slow")

        host.slowMs = 20
        openPipe(server).use { stuck ->
            stuck.send(putChecked("p-slow", smallData.size))
            awaitBusy(host)
            host.slowMs = 0
            val began = System.nanoTime()
            openPipe(server).use { next ->
                next.send(putChecked("p-slow", smallData.size))
                val go = next.expect("go")
                assertQuick(began)
                // Paused, not discarded: the part is all there.
                assertEquals("pause p-slow", host.next())
                assertEquals(held.toLong(), go.getLong("offset"))
                assertEquals(sha256Hex(smallData.copyOf(held)), go.getString("prefixSha256"))
                next.output.write(smallData, held, smallData.size - held)
                next.output.flush()
                next.send(msg("done", "sha256" to sha256Hex(smallData)))
                next.expect("saved")
                assertEquals("finish p-slow", host.next())
                assertArrayEquals(smallData, host.done.getValue("p-slow"))
            }
            assertTrue(stuck.closed())
        }
    }

    @Test
    fun cancelInterruptsSlowPrefixOfGet() {
        val host = Host14()
        host.files["s-slow"] = smallData
        val server = server(host)
        Wire(server.boundPort).use { link ->
            link.open("link")
            host.expect("link true")
            host.slowMs = 20
            openPipe(server).use { pipe ->
                val offset = 6_000
                pipe.send(
                    msg(
                        "get", "id" to "s-slow", "offset" to offset, "hash" to "sha256",
                        "prefixSha256" to sha256Hex(smallData.copyOf(offset)),
                    ),
                )
                awaitBusy(host)
                val began = System.nanoTime()
                link.send(msg("cancel", "id" to "s-slow"))
                host.expect("cancelled s-slow")
                assertQuick(began)
                assertTrue(pipe.closed())
            }
        }
    }

    @Test
    fun fileCutShortInsideThePrefixStartsAgainInPlace() {
        val host = Host14()
        val short = smallData.copyOf(4_000)
        host.files["s-cut"] = short
        val server = server(host)
        openPipe(server).use { pipe ->
            for (prefix in listOf(sha256Hex(smallData.copyOf(6_000)), null)) {
                host.sizeBefore = smallData.size
                val get = msg("get", "id" to "s-cut", "offset" to 6_000, "hash" to "sha256")
                pipe.send(if (prefix == null) get else get.put("prefixSha256", prefix))
                val data = pipe.expect("data")
                assertTrue(data.getBoolean("reset"))
                assertEquals(0L, data.getLong("offset"))
                assertEquals(short.size.toLong(), data.getLong("size"))
                assertArrayEquals(short, pipe.bytes(short.size))
                assertEquals(sha256Hex(short), pipe.expect("done").getString("sha256"))
            }
        }
    }

    @Test
    fun fileCutShortInsideTheBodyClosesThePipeWithoutFailedAndCanBeFetchedAgain() {
        val host = Host14()
        val short = smallData.copyOf(4_000)
        host.files["s-cut"] = short
        val server = server(host)
        Wire(server.boundPort).use { link ->
            link.open("link")
            for (checked in listOf(true, false)) {
                fun get(offset: Int) = msg("get", "id" to "s-cut", "offset" to offset)
                    .also { if (checked) it.put("hash", "sha256") }
                host.sizeBefore = smallData.size
                openPipe(server).use { pipe ->
                    pipe.send(get(0))
                    assertEquals(smallData.size.toLong(), pipe.expect("data").getLong("size"))
                    assertTrue(pipe.closed())
                }
                // `failed` would have been written before the pipe closed.
                link.send(msg("ping"))
                link.expect("pong")

                openPipe(server).use { pipe ->
                    pipe.send(get(if (checked) 5_000 else 0))
                    val data = pipe.expect("data")
                    assertEquals(checked, data.optBoolean("reset"))
                    assertEquals(short.size.toLong(), data.getLong("size"))
                    assertArrayEquals(short, pipe.bytes(short.size))
                    if (checked) assertEquals(sha256Hex(short), pipe.expect("done").getString("sha256"))
                }
            }
        }
    }

    @Test
    fun getCheckedHappyPathAndZeroByteFile() {
        val host = Host14()
        host.files["s-big"] = largeData
        host.files["s-empty"] = ByteArray(0)
        val server = server(host)

        openPipe(server).use { pipe ->
            // Full file from offset 0.
            pipe.send(msg("get", "id" to "s-big", "offset" to 0, "hash" to "sha256"))
            val data = pipe.expect("data")
            assertEquals(largeData.size.toLong(), data.getLong("size"))
            assertEquals(0L, data.getLong("offset"))
            assertEquals("sha256", data.getString("hash"))
            assertFalse(data.has("reset"))
            assertArrayEquals(largeData, pipe.bytes(largeData.size))
            val done = pipe.expect("done")
            val expectedHex = sha256Hex(largeData)
            assertTrue(isValidSha256Hex(done.getString("sha256")))
            assertEquals(expectedHex, done.getString("sha256"))
            assertFalse(done.has("aborted"))

            // 0-byte file from offset 0 -> 0 raw bytes followed by done with empty SHA-256.
            pipe.send(msg("get", "id" to "s-empty", "offset" to 0, "hash" to "sha256"))
            val emptyData = pipe.expect("data")
            assertEquals(0L, emptyData.getLong("size"))
            assertEquals(0L, emptyData.getLong("offset"))
            assertEquals("sha256", emptyData.getString("hash"))
            assertFalse(emptyData.has("reset"))
            val emptyDone = pipe.expect("done")
            assertEquals(EMPTY_SHA256, emptyDone.getString("sha256"))

            // Missing file -> no/gone and NO done frame; pipe remains usable.
            pipe.send(msg("get", "id" to "s-missing", "offset" to 0, "hash" to "sha256"))
            assertEquals("gone", pipe.expect("no").getString("why"))
            pipe.send(msg("get", "id" to "s-empty", "offset" to 0, "hash" to "sha256"))
            assertEquals(0L, pipe.expect("data").getLong("size"))
            assertEquals(EMPTY_SHA256, pipe.expect("done").getString("sha256"))
        }
    }

    @Test
    fun getCheckedResumeMatchingPrefixSmallLargeExactSizeAndOmittedPrefix() {
        val host = Host14()
        host.files["s-small"] = smallData
        host.files["s-large"] = largeData
        val server = server(host)

        openPipe(server).use { pipe ->
            // Small file (prefix + tail fit in single 256 KiB read buffer!).
            val smallOffset = 3_333
            pipe.send(
                msg(
                    "get",
                    "id" to "s-small",
                    "offset" to smallOffset,
                    "hash" to "sha256",
                    "prefixSha256" to sha256Hex(smallData.copyOf(smallOffset)),
                ),
            )
            val d1 = pipe.expect("data")
            assertEquals(smallOffset.toLong(), d1.getLong("offset"))
            assertEquals("sha256", d1.getString("hash"))
            assertFalse(d1.has("reset"))
            assertArrayEquals(smallData.copyOfRange(smallOffset, smallData.size), pipe.bytes(smallData.size - smallOffset))
            assertEquals(sha256Hex(smallData), pipe.expect("done").getString("sha256"))

            // Large multi-buffer file resume with matching prefixSha256.
            val largeOffset = 700_001
            pipe.send(
                msg(
                    "get",
                    "id" to "s-large",
                    "offset" to largeOffset,
                    "hash" to "sha256",
                    "prefixSha256" to sha256Hex(largeData.copyOf(largeOffset)),
                ),
            )
            val d2 = pipe.expect("data")
            assertEquals(largeOffset.toLong(), d2.getLong("offset"))
            assertEquals("sha256", d2.getString("hash"))
            assertFalse(d2.has("reset"))
            assertArrayEquals(largeData.copyOfRange(largeOffset, largeData.size), pipe.bytes(largeData.size - largeOffset))
            assertEquals(sha256Hex(largeData), pipe.expect("done").getString("sha256"))

            // Resume at offset == size (0 raw bytes, done.sha256 still covers whole file).
            pipe.send(
                msg(
                    "get",
                    "id" to "s-small",
                    "offset" to smallData.size,
                    "hash" to "sha256",
                    "prefixSha256" to sha256Hex(smallData),
                ),
            )
            val d3 = pipe.expect("data")
            assertEquals(smallData.size.toLong(), d3.getLong("offset"))
            assertFalse(d3.has("reset"))
            assertEquals(sha256Hex(smallData), pipe.expect("done").getString("sha256"))

            // Resume with offset > 0 and prefixSha256 omitted (optional in get per PROTOCOL.md §7).
            pipe.send(msg("get", "id" to "s-small", "offset" to smallOffset, "hash" to "sha256"))
            val d4 = pipe.expect("data")
            assertEquals(smallOffset.toLong(), d4.getLong("offset"))
            assertFalse(d4.has("reset"))
            assertArrayEquals(smallData.copyOfRange(smallOffset, smallData.size), pipe.bytes(smallData.size - smallOffset))
            assertEquals(sha256Hex(smallData), pipe.expect("done").getString("sha256"))
        }
    }

    @Test
    fun getCheckedResumeMismatchedPrefixAndOffsetGreaterThanSizeResetInPlaceOnSamePipe() {
        val host = Host14()
        host.files["s-large"] = largeData
        host.files["s-empty"] = ByteArray(0)
        val server = server(host)

        openPipe(server).use { pipe ->
            // 1. Mismatched prefixSha256 -> reset:true, offset:0, streams whole file on same pipe.
            val wrongPrefix = "0".repeat(64)
            pipe.send(
                msg(
                    "get",
                    "id" to "s-large",
                    "offset" to 500_000,
                    "hash" to "sha256",
                    "prefixSha256" to wrongPrefix,
                ),
            )
            val d1 = pipe.expect("data")
            assertEquals(0L, d1.getLong("offset"))
            assertTrue(d1.getBoolean("reset"))
            assertEquals("sha256", d1.getString("hash"))
            assertEquals(largeData.size.toLong(), d1.getLong("size"))
            assertArrayEquals(largeData, pipe.bytes(largeData.size))
            assertEquals(sha256Hex(largeData), pipe.expect("done").getString("sha256"))

            // 2. offset > size -> reset:true, offset:0, streams whole file on same pipe.
            pipe.send(
                msg(
                    "get",
                    "id" to "s-large",
                    "offset" to largeData.size + 4096,
                    "hash" to "sha256",
                    "prefixSha256" to wrongPrefix,
                ),
            )
            val d2 = pipe.expect("data")
            assertEquals(0L, d2.getLong("offset"))
            assertTrue(d2.getBoolean("reset"))
            assertEquals("sha256", d2.getString("hash"))
            assertArrayEquals(largeData, pipe.bytes(largeData.size))
            assertEquals(sha256Hex(largeData), pipe.expect("done").getString("sha256"))

            // 3. offset > size on 0-byte file -> reset:true, offset:0, 0 raw bytes + empty SHA-256 on same pipe.
            pipe.send(msg("get", "id" to "s-empty", "offset" to 10, "hash" to "sha256"))
            val d3 = pipe.expect("data")
            assertEquals(0L, d3.getLong("size"))
            assertEquals(0L, d3.getLong("offset"))
            assertTrue(d3.getBoolean("reset"))
            assertEquals("sha256", d3.getString("hash"))
            assertEquals(EMPTY_SHA256, pipe.expect("done").getString("sha256"))
        }
    }

    @Test
    fun getCheckedMidStreamMutationEmitsDoneAbortedChanged() {
        val host = Host14()
        host.files["s-mut"] = smallData
        host.sourceUnchanged = false
        val server = server(host)

        openPipe(server).use { pipe ->
            pipe.send(msg("get", "id" to "s-mut", "offset" to 0, "hash" to "sha256"))
            val data = pipe.expect("data")
            assertEquals(smallData.size.toLong(), data.getLong("size"))
            assertEquals("sha256", data.getString("hash"))
            // Exact size - offset raw bytes still precede the done frame.
            assertArrayEquals(smallData, pipe.bytes(smallData.size))
            val done = pipe.expect("done")
            assertTrue(done.getBoolean("aborted"))
            assertEquals("changed", done.getString("why"))
            assertFalse(done.has("sha256"))

            // Pipe remains synchronized and reusable after aborted done.
            host.sourceUnchanged = true
            pipe.send(msg("get", "id" to "s-mut", "offset" to 0, "hash" to "sha256"))
            pipe.expect("data")
            assertArrayEquals(smallData, pipe.bytes(smallData.size))
            assertEquals(sha256Hex(smallData), pipe.expect("done").getString("sha256"))
        }
    }

    @Test
    fun getV13InteropWithoutHashHasNoHashResetOrDoneFrame() {
        val host = Host14()
        host.files["s-v13"] = smallData
        val server = server(host)

        openPipe(server).use { pipe ->
            pipe.send(msg("get", "id" to "s-v13", "offset" to 0))
            val d1 = pipe.expect("data")
            assertFalse(d1.has("hash"))
            assertFalse(d1.has("reset"))
            assertArrayEquals(smallData, pipe.bytes(smallData.size))

            // Next request immediately follows without reading any done frame.
            pipe.send(msg("get", "id" to "s-v13", "offset" to smallData.size + 1))
            assertEquals("gone", pipe.expect("no").getString("why"))

            // Unsupported hash value is rejected with no/bad.
            pipe.send(msg("get", "id" to "s-v13", "offset" to 0, "hash" to "md5"))
            assertEquals("bad", pipe.expect("no").getString("why"))
        }
    }

    @Test
    fun putCheckedHappyPathAndZeroByteFile() {
        val host = Host14()
        val server = server(host)

        openPipe(server).use { pipe ->
            // Full upload from offset 0.
            pipe.send(putChecked("p-1", largeData.size, "big.bin"))
            val go = pipe.expect("go")
            assertEquals(0L, go.getLong("offset"))
            assertFalse(go.has("prefixSha256"))
            pipe.output.write(largeData)
            pipe.output.flush()
            pipe.send(msg("done", "sha256" to sha256Hex(largeData)))
            assertEquals("Download/Trey/big.bin", pipe.expect("saved").getString("where"))
            assertEquals("finish p-1", host.next())
            assertArrayEquals(largeData, host.done.getValue("p-1"))

            // Repeat of already-saved id -> immediate saved, NO done frame expected.
            pipe.send(putChecked("p-1", largeData.size, "big.bin"))
            assertEquals("done/p-1", pipe.expect("saved").getString("where"))

            // Refused put -> immediate no, NO done frame expected.
            pipe.send(putChecked("p-full", 10, "nope.bin"))
            assertEquals("full", pipe.expect("no").getString("why"))

            // 0-byte checked upload -> go offset 0, 0 raw bytes, done with empty SHA-256 -> saved.
            pipe.send(putChecked("p-0", 0, "empty.txt"))
            val go0 = pipe.expect("go")
            assertEquals(0L, go0.getLong("offset"))
            assertFalse(go0.has("prefixSha256"))
            pipe.send(msg("done", "sha256" to EMPTY_SHA256))
            assertEquals("Download/Trey/empty.txt", pipe.expect("saved").getString("where"))
            assertEquals("finish p-0", host.next())
            assertEquals(0, host.done.getValue("p-0").size)
        }
    }

    @Test
    fun putCheckedResumeReturnsGoPrefixSha256AndVerifiesWholeFileHash() {
        val host = Host14()
        val server = server(host)
        val split = 450_000

        // First pipe sends partial bytes then drops before finishing.
        openPipe(server).use { first ->
            first.send(putChecked("p-res", largeData.size, "resume.bin"))
            assertEquals(0L, first.expect("go").getLong("offset"))
            first.output.write(largeData, 0, split)
            first.output.flush()
        }
        host.expect("pause p-res")

        // Second pipe resumes: phone computes go.prefixSha256 via sink.readPrefix().
        openPipe(server).use { second ->
            second.send(putChecked("p-res", largeData.size, "resume.bin"))
            val go = second.expect("go")
            assertEquals(split.toLong(), go.getLong("offset"))
            val prefixHash = go.getString("prefixSha256")
            assertTrue(isValidSha256Hex(prefixHash))
            assertEquals(sha256Hex(largeData.copyOf(split)), prefixHash)

            second.output.write(largeData, split, largeData.size - split)
            second.output.flush()
            second.send(msg("done", "sha256" to sha256Hex(largeData)))
            assertEquals("Download/Trey/resume.bin", second.expect("saved").getString("where"))
            assertEquals("finish p-res", host.next())
            assertArrayEquals(largeData, host.done.getValue("p-res"))
        }
    }

    @Test
    fun putCheckedResumeFallsBackToOffsetZeroWhenPrefixUnreadable() {
        val host = Host14()
        val server = server(host)

        // Seed partial bytes on the phone.
        openPipe(server).use { first ->
            first.send(putChecked("p-noread", smallData.size, "noread.bin"))
            assertEquals(0L, first.expect("go").getLong("offset"))
            first.output.write(smallData, 0, 2_000)
            first.output.flush()
        }
        host.expect("pause p-noread")

        // Now sink.readPrefix() returns false -> phone discards partial and answers go with offset:0.
        host.allowReadPrefix = false
        openPipe(server).use { second ->
            second.send(putChecked("p-noread", smallData.size, "noread.bin"))
            val go = second.expect("go")
            assertEquals(0L, go.getLong("offset"))
            assertFalse(go.has("prefixSha256"))
            assertEquals("discard p-noread", host.next())

            second.output.write(smallData)
            second.output.flush()
            second.send(msg("done", "sha256" to sha256Hex(smallData)))
            assertEquals("Download/Trey/noread.bin", second.expect("saved").getString("where"))
            assertEquals("finish p-noread", host.next())
            assertArrayEquals(smallData, host.done.getValue("p-noread"))
        }
    }

    @Test
    fun putCheckedHashMismatchAndAbortedDiscardSinkAndReplyNo() {
        val host = Host14()
        val server = server(host)

        openPipe(server).use { pipe ->
            // 1. Mismatched done.sha256 -> sink.discard(), NO sink.finish(), reply no/corrupt.
            pipe.send(putChecked("p-bad-hash", smallData.size, "bad.bin"))
            assertEquals(0L, pipe.expect("go").getLong("offset"))
            pipe.output.write(smallData)
            pipe.output.flush()
            pipe.send(msg("done", "sha256" to "f".repeat(64)))
            assertEquals("corrupt", pipe.expect("no").getString("why"))
            assertEquals("discard p-bad-hash", host.next())
            assertFalse(host.done.containsKey("p-bad-hash"))
            assertFalse(host.parts.containsKey("p-bad-hash"))

            // 2. Uppercase hash in done.sha256 is invalid -> discard + no/corrupt.
            pipe.send(putChecked("p-upper-hash", smallData.size, "upper.bin"))
            assertEquals(0L, pipe.expect("go").getLong("offset"))
            pipe.output.write(smallData)
            pipe.output.flush()
            pipe.send(msg("done", "sha256" to sha256Hex(smallData).uppercase()))
            assertEquals("corrupt", pipe.expect("no").getString("why"))
            assertEquals("discard p-upper-hash", host.next())
            assertFalse(host.done.containsKey("p-upper-hash"))

            // 3. done.aborted == true -> sink.discard(), NO sink.finish(), reply no/gone.
            pipe.send(putChecked("p-aborted", smallData.size, "changed.bin"))
            assertEquals(0L, pipe.expect("go").getLong("offset"))
            pipe.output.write(smallData)
            pipe.output.flush()
            pipe.send(msg("done", "aborted" to true, "why" to "changed"))
            assertEquals("gone", pipe.expect("no").getString("why"))
            assertEquals("discard p-aborted", host.next())
            assertFalse(host.done.containsKey("p-aborted"))
            assertFalse(host.parts.containsKey("p-aborted"))

            // 4. Pipe remains reusable after corrupt/aborted rejections.
            pipe.send(putChecked("p-ok", smallData.size, "ok.bin"))
            assertEquals(0L, pipe.expect("go").getLong("offset"))
            pipe.output.write(smallData)
            pipe.output.flush()
            pipe.send(msg("done", "sha256" to sha256Hex(smallData)))
            assertEquals("Download/Trey/ok.bin", pipe.expect("saved").getString("where"))
            assertEquals("finish p-ok", host.next())
            assertArrayEquals(smallData, host.done.getValue("p-ok"))
            assertTrue(host.events.isEmpty())
        }
    }

    @Test
    fun putV13InteropWithoutHashHasNoPrefixSha256AndNoDoneFrame() {
        val host = Host14()
        val server = server(host)
        val split = 4_000

        // Partial v1.3 upload.
        openPipe(server).use { first ->
            first.send(putV13("p-v13", smallData.size, "v13.bin"))
            val go1 = first.expect("go")
            assertEquals(0L, go1.getLong("offset"))
            assertFalse(go1.has("prefixSha256"))
            first.output.write(smallData, 0, split)
            first.output.flush()
        }
        host.expect("pause p-v13")

        // Resumed v1.3 upload: go has offset > 0, NO prefixSha256, NO done frame needed.
        openPipe(server).use { second ->
            second.send(putV13("p-v13", smallData.size, "v13.bin"))
            val go2 = second.expect("go")
            assertEquals(split.toLong(), go2.getLong("offset"))
            assertFalse(go2.has("prefixSha256"))
            second.output.write(smallData, split, smallData.size - split)
            second.output.flush()
            assertEquals("Download/Trey/v13.bin", second.expect("saved").getString("where"))
            assertEquals("finish p-v13", host.next())
            assertArrayEquals(smallData, host.done.getValue("p-v13"))

            // Unsupported hash value is rejected with no/bad.
            second.send(
                msg(
                    "put",
                    "id" to "p-bad-algo",
                    "name" to "x.bin",
                    "dir" to "",
                    "mime" to "x/y",
                    "size" to 5,
                    "mtime" to 1,
                    "hash" to "sha512",
                ),
            )
            assertEquals("bad", second.expect("no").getString("why"))
        }
    }

    @Test
    fun putCheckedResumeAtExactSizeZeroRemainingBytesAndZeroByteMismatch() {
        val host = Host14()
        val server = server(host)

        // Drop right after sending all bytes but before sending `done`.
        openPipe(server).use { first ->
            first.send(putChecked("p-full-partial", smallData.size, "almost.bin"))
            assertEquals(0L, first.expect("go").getLong("offset"))
            first.output.write(smallData)
            first.output.flush()
        }
        host.expect("pause p-full-partial")

        // Resuming gets go with offset == size and prefixSha256 == full hash; 0 raw bytes + done -> saved.
        openPipe(server).use { second ->
            second.send(putChecked("p-full-partial", smallData.size, "almost.bin"))
            val go = second.expect("go")
            assertEquals(smallData.size.toLong(), go.getLong("offset"))
            assertEquals(sha256Hex(smallData), go.getString("prefixSha256"))
            second.send(msg("done", "sha256" to sha256Hex(smallData)))
            assertEquals("Download/Trey/almost.bin", second.expect("saved").getString("where"))
            assertEquals("finish p-full-partial", host.next())
            assertArrayEquals(smallData, host.done.getValue("p-full-partial"))

            // 0-byte upload with wrong done.sha256 -> discard + no/corrupt.
            second.send(putChecked("p-0-bad", 0, "empty-bad.txt"))
            assertEquals(0L, second.expect("go").getLong("offset"))
            second.send(msg("done", "sha256" to "0".repeat(64)))
            assertEquals("corrupt", second.expect("no").getString("why"))
            assertEquals("discard p-0-bad", host.next())
            assertFalse(host.done.containsKey("p-0-bad"))
        }
    }

    @Test
    fun fakeHostSupportsCheckedResumeDiscardAndGetUnchanged() {
        val root = File("build/scratch/trey14-fake-test")
        root.deleteRecursively()
        val photo = File(root, "photos/sample.jpg").apply {
            parentFile.mkdirs()
            writeBytes(smallData)
        }
        val fake = FakeHost("Fake14", File(root, "photos"), File(root, "out"), File(root, "state"), 0.0) {}
        fake.savePeer(Peer(laptopIdentity.pin, "LAPTOP"))
        fake.addOffer("s-fake-1", photo)
        val server = PhoneServer(fake, phoneIdentity, 0).also {
            servers.add(it)
            it.start()
        }

        // Checked put resume on real filesystem partial + discard on corrupt hash.
        openPipe(server).use { first ->
            first.send(putChecked("p-fake-res", smallData.size, "res.bin"))
            assertEquals(0L, first.expect("go").getLong("offset"))
            first.output.write(smallData, 0, 3_000)
            first.output.flush()
        }
        openPipe(server).use { second ->
            second.send(putChecked("p-fake-res", smallData.size, "res.bin"))
            val go = second.expect("go")
            assertEquals(3_000L, go.getLong("offset"))
            assertEquals(sha256Hex(smallData.copyOf(3_000)), go.getString("prefixSha256"))
            second.output.write(smallData, 3_000, smallData.size - 3_000)
            second.output.flush()
            second.send(msg("done", "sha256" to "a".repeat(64)))
            assertEquals("corrupt", second.expect("no").getString("why"))
            assertFalse(File(root, "out/.partial/p-fake-res").exists())

            // Re-upload from scratch now succeeds.
            second.send(putChecked("p-fake-res", smallData.size, "res.bin"))
            assertEquals(0L, second.expect("go").getLong("offset"))
            second.output.write(smallData)
            second.output.flush()
            second.send(msg("done", "sha256" to sha256Hex(smallData)))
            assertEquals("saved", second.expect("saved").getString("t"))
            assertArrayEquals(smallData, File(root, "out/res.bin").readBytes())

            // Checked get with matching prefix on FakeHost.
            second.send(
                msg(
                    "get",
                    "id" to "s-fake-1",
                    "offset" to 2_500,
                    "hash" to "sha256",
                    "prefixSha256" to sha256Hex(smallData.copyOf(2_500)),
                ),
            )
            val data = second.expect("data")
            assertEquals(2_500L, data.getLong("offset"))
            assertEquals("sha256", data.getString("hash"))
            assertArrayEquals(smallData.copyOfRange(2_500, smallData.size), second.bytes(smallData.size - 2_500))
            assertEquals(sha256Hex(smallData), second.expect("done").getString("sha256"))
        }
    }
}
