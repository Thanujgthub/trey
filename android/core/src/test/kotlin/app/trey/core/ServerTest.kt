package app.trey.core

import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.Socket
import java.util.concurrent.CountDownLatch
import kotlin.random.Random

class ServerTest {
    private val servers = ArrayList<PhoneServer>()
    private val data = Random(1).nextBytes(1_500_000)

    private fun server(host: TestHost = TestHost()): PhoneServer =
        PhoneServer(host, phoneIdentity, 0).also {
            servers.add(it)
            it.start()
        }

    @After
    fun stop() = servers.forEach { it.stop() }

    private fun link(server: PhoneServer, host: TestHost): Wire {
        val wire = Wire(server.boundPort)
        assertEquals("welcome", wire.open("link").getString("t"))
        host.expect("link true")
        return wire
    }

    private fun pipe(server: PhoneServer): Wire {
        val wire = Wire(server.boundPort)
        assertEquals("ready", wire.open("pipe").getString("t"))
        return wire
    }

    private fun put(id: String, size: Int, name: String = "a.bin") =
        msg("put", "id" to id, "name" to name, "dir" to "", "mime" to "x/y", "size" to size, "mtime" to 5)

    private fun ping(link: Wire) {
        link.send(msg("ping"))
        link.expect("pong")
    }

    @Test
    fun unpairedIsRefused() {
        val server = server(TestHost(paired = false))
        for (role in listOf("link", "pipe")) {
            Wire(server.boundPort).use {
                assertEquals("unpaired", it.open(role).getString("why"))
                assertTrue(it.closed())
            }
        }
        Wire(server.boundPort).use { assertEquals("closed", it.open("pair", "commit" to b64(ByteArray(32))).getString("why")) }
        Wire(server.boundPort).use {
            it.send(msg("open", "v" to 2, "as" to "link"))
            assertEquals("version", it.expect("refuse").getString("why"))
        }
    }

    private class Attempt(val wire: Wire, val code: String)

    private fun startPairing(server: PhoneServer, host: TestHost, honest: Boolean = true): Attempt {
        val nonceL = Random.nextBytes(32)
        val wire = Wire(server.boundPort)
        val reply = wire.open("pair", "commit" to b64(sha256(if (honest) nonceL else ByteArray(32))))
        assertEquals("pair", reply.getString("t"))
        val nonceP = java.util.Base64.getDecoder().decode(reply.getString("nonce"))
        wire.send(msg("pair", "nonce" to b64(nonceL)))
        if (!honest) return Attempt(wire, "")
        val pin = { hex: String -> ByteArray(32) { hex.substring(it * 2, it * 2 + 2).toInt(16).toByte() } }
        val code = pairCode(pin(laptopIdentity.pin), pin(phoneIdentity.pin), nonceL, nonceP)
        val compare = host.nextPair() as PairState.Compare
        assertEquals(code, compare.code)
        assertEquals("LAPTOP", compare.laptop)
        assertFalse(compare.saidYes)
        return Attempt(wire, code)
    }

    @Test
    fun pairingOwnerFirst() {
        val host = TestHost(paired = false)
        val server = server(host)
        server.openPairing()
        assertTrue(host.nextPair() === PairState.Looking)
        val attempt = startPairing(server, host)
        Wire(server.boundPort).use { assertEquals("busy", it.open("pair", "commit" to b64(ByteArray(32))).getString("why")) }
        server.answerPairing(true)
        attempt.wire.expect("yes")
        assertTrue((host.nextPair() as PairState.Compare).saidYes)
        assertNull(host.saved)
        attempt.wire.send(msg("yes"))
        assertTrue(host.nextPair() === PairState.Closed)
        assertEquals(Peer(laptopIdentity.pin, "LAPTOP"), host.saved)
        attempt.wire.close()
        link(server, host).close()
    }

    @Test
    fun pairingLaptopFirst() {
        val host = TestHost(paired = false)
        val server = server(host)
        server.openPairing()
        host.nextPair()
        val attempt = startPairing(server, host)
        attempt.wire.send(msg("yes"))
        Thread.sleep(200)
        assertNull(host.saved)
        server.answerPairing(true)
        attempt.wire.expect("yes")
        assertEquals("LAPTOP", host.saved?.name)
        assertTrue(host.nextPair() === PairState.Closed)
    }

    @Test
    fun pairingFailsAndAfterThreeMustBeOpenedAgain() {
        val host = TestHost(paired = false)
        val server = server(host)
        server.openPairing()
        host.nextPair()

        val first = startPairing(server, host)
        server.answerPairing(false)
        first.wire.expect("no")
        assertEquals("refused", (host.nextPair() as PairState.Failed).why)

        startPairing(server, host).wire.send(msg("no"))
        assertEquals("no", (host.nextPair() as PairState.Failed).why)

        val wrong = startPairing(server, host, honest = false)
        assertTrue(wrong.wire.closed())
        assertEquals("broken", (host.nextPair() as PairState.Failed).why)
        Wire(server.boundPort).use { assertEquals("closed", it.open("pair", "commit" to b64(ByteArray(32))).getString("why")) }
        assertTrue(host.pairStates.isEmpty())
        assertNull(host.saved)

        server.openPairing()
        assertTrue(host.nextPair() === PairState.Looking)
        startPairing(server, host)
    }

    @Test
    fun aLaptopThatForgotThisPhoneMayPairAgainAnyTime() {
        val host = TestHost()
        val server = server(host)
        Wire(server.boundPort, strangerIdentity).use { assertEquals("closed", it.open("pair", "commit" to b64(ByteArray(32))).getString("why")) }

        val refused = startPairing(server, host)
        server.answerPairing(false)
        refused.wire.expect("no")
        assertTrue(host.nextPair() === PairState.Closed)
        assertEquals("LAPTOP", host.saved?.name)

        val attempt = startPairing(server, host)
        attempt.wire.send(msg("yes"))
        Thread.sleep(200)
        server.answerPairing(true)
        attempt.wire.expect("yes")
        assertTrue(host.nextPair() === PairState.Closed)
        link(server, host).close()
    }

    @Test
    fun welcomeThenWaitingThings() {
        val host = TestHost()
        host.offers.add(Offer("s-1", "a.jpg", "image/jpeg", 3, 4, byteArrayOf(1, 2), Batch("b-1", 1, 2)))
        host.texts.add(OutText("t-1", "hello"))
        val server = server(host)
        val link = Wire(server.boundPort)
        val welcome = link.open("link")
        assertEquals("welcome", welcome.getString("t"))
        assertEquals(50, welcome.getInt("battery"))
        assertEquals(server.boundPort, welcome.getInt("port"))
        assertEquals("192.168.1.2", welcome.getJSONArray("addrs").getString(0))
        assertEquals("share", link.expect("text").getString("how"))
        val offer = link.expect("offer")
        assertEquals("s-1", offer.getString("id"))
        assertEquals("AQI=", offer.getString("thumb"))
        assertEquals(2, offer.getJSONObject("batch").getInt("of"))
        host.expect("link true")
        assertTrue(server.connected)

        server.statusChanged()
        host.battery = 49
        server.statusChanged()
        assertEquals(49, link.expect("status").getInt("battery"))
        server.copy("x")
        link.expect("text").let { assertEquals("copy" to false, it.getString("how") to it.has("secret")) }
        server.copy("x", secret = true)
        link.expect("text").let { assertEquals("copy" to true, it.getString("how") to it.getBoolean("secret")) }
        link.send(msg("got", "id" to "s-1"))
        host.expect("delivered s-1")
        link.close()
        host.expect("link false")
        assertFalse(server.connected)
    }

    @Test
    fun slowOffersHoldNothingUp() {
        val host = TestHost()
        host.offers.add(Offer("s-1", "a.jpg", "image/jpeg", 3, 4, null, null))
        host.texts.add(OutText("t-1", "hello"))
        val built = CountDownLatch(1)
        host.beforeOffer = { built.await() }
        val link = link(server(host), host)
        link.expect("text")
        ping(link)
        built.countDown()
        assertEquals("s-1", link.expect("offer").getString("id"))
    }

    @Test
    fun textsFromTheLaptopAndShots() {
        val host = TestHost()
        val server = server(host)
        val link = link(server, host)
        repeat(2) {
            link.send(msg("text", "id" to "t-9", "text" to "hi", "how" to "share"))
            assertEquals("t-9", link.expect("got").getString("id"))
        }
        link.send(msg("text", "id" to "t-10", "text" to "yo", "how" to "copy"))
        link.send(msg("text", "id" to "t-11", "text" to "pw", "how" to "copy", "secret" to true))
        assertEquals("text t-9 hi share", host.next())
        assertEquals("text t-10 yo copy", host.next())
        assertEquals("text t-11 pw copy secret", host.next())

        host.shotCount = 25
        link.send(msg("photos", "before" to JSONObject.NULL, "limit" to 60))
        val sizes = List(3) { link.expect("shots").let { it.getJSONArray("items").length() to it.getBoolean("end") } }
        assertEquals(listOf(10 to false, 10 to false, 5 to true), sizes)
        server.shotsGone(listOf("m-1"))
        assertEquals("m-1", link.expect("shot.gone").getJSONArray("ids").getString(0))
    }

    @Test
    fun picturesRingAndCodes() {
        val host = TestHost()
        val server = server(host)
        val link = link(server, host)
        fun picture(data: String) = link.send(msg("picture", "id" to "c-1", "mime" to "image/png", "data" to data))
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
        picture("not base64!")
        picture(b64("GIF89a".toByteArray()))
        picture(b64(png.copyOf(3_000_001)))
        link.send(msg("picture", "id" to "c-2"))
        picture(b64(png.copyOf(3_000_000)))
        picture(b64(byteArrayOf(-1, -40, -1, 0)))
        link.send(msg("ring", "on" to true))
        assertEquals("picture image/png 3000000", host.next())
        assertEquals("picture image/jpeg 4", host.next())
        assertEquals("ring true", host.next())
        server.ring(false)
        assertFalse(link.expect("ring").getBoolean("on"))

        assertFalse(server.code("482913", "Bank", "Messages"))
        link.send(msg("want", "codes" to true))
        ping(link)
        assertTrue(server.code("482913", "B".repeat(70), "Messages"))
        link.expect("code").let { assertEquals("482913" to 60, it.getString("code") to it.getString("from").length) }
        val next = Wire(server.boundPort)
        next.open("link")
        ping(next)
        assertFalse(server.code("482913", "Bank", "Messages"))

        host.lacks = listOf("copy", "codes")
        server.statusChanged()
        assertEquals("codes", next.expect("status").getJSONArray("lacks").getString(1))
    }

    @Test
    fun aCopiedPictureLivesUntilGotFailedOrTheNextCopy() {
        val host = TestHost()
        val server = server(host)
        val gone = ArrayList<String>()
        fun offer(id: String) = server.offerCopy(
            Offer(id, "picture.png", "image/png", 3, 4),
            { Opened.No("unreadable") }, // tells the copy apart from the host, which says "gone"
            { synchronized(gone) { gone.add(id) } },
        )
        assertFalse(offer("s-0"))
        var link = link(server, host)
        var pipe = pipe(server)
        fun readable(id: String): Boolean {
            pipe.send(msg("get", "id" to id, "offset" to 0))
            return pipe.expect("no").getString("why") == "unreadable"
        }

        assertTrue(offer("s-1"))
        assertEquals("copy", link.expect("offer").getString("how"))
        assertTrue(readable("s-1"))
        offer("s-2")
        link.expect("offer")
        assertFalse(readable("s-1"))
        link.send(msg("got", "id" to "s-2"))
        ping(link)
        assertFalse(readable("s-2"))
        offer("s-3")
        link.expect("offer")
        link.send(msg("failed", "id" to "s-3", "why" to "full"))
        ping(link)
        offer("s-4")
        link.expect("offer")
        server.copy("text")
        link.expect("text")
        offer("s-5")
        link.expect("offer")
        assertEquals(listOf("s-0", "s-1", "s-2", "s-3", "s-4"), synchronized(gone) { gone.toList() })

        // Not repeated after a welcome; orphaned pipes from the old link are closed.
        link.close()
        host.expect("link false")
        assertTrue(pipe.closed())
        link = link(server, host)
        pipe = pipe(server)
        ping(link)
        assertTrue(readable("s-5"))
        assertTrue(host.events.toString(), host.events.isEmpty())
        server.stop()
        assertEquals("s-5", gone.last())
    }

    @Test
    fun getWholeAndFromOffset() {
        val host = TestHost()
        host.files["s-1"] = data
        val pipe = pipe(server(host))
        for (offset in listOf(0, 700_001, data.size)) {
            pipe.send(msg("get", "id" to "s-1", "offset" to offset))
            assertEquals(data.size, pipe.expect("data").getInt("size"))
            assertArrayEquals(data.copyOfRange(offset, data.size), pipe.bytes(data.size - offset))
        }
        pipe.send(msg("get", "id" to "s-1", "offset" to data.size + 1))
        assertEquals("gone", pipe.expect("no").getString("why"))
        pipe.send(msg("get", "id" to "s-2", "offset" to 0))
        assertEquals("gone", pipe.expect("no").getString("why"))
    }

    @Test
    fun putBrokenThenResumed() {
        val host = TestHost()
        val server = server(host)
        val first = pipe(server)
        first.send(put("p-1", data.size))
        assertEquals(0, first.expect("go").getInt("offset"))
        first.output.write(data, 0, 600_000)
        first.output.flush()
        first.close()
        host.expect("pause p-1")

        val second = pipe(server)
        second.send(put("p-1", data.size))
        val offset = second.expect("go").getInt("offset")
        assertEquals(600_000, offset)
        second.output.write(data, offset, data.size - offset)
        second.output.flush()
        assertEquals("Download/Trey/a.bin", second.expect("saved").getString("where"))
        assertArrayEquals(sha256(data), sha256(host.done.getValue("p-1")))
        second.send(put("p-1", data.size))
        second.expect("saved")
        assertEquals("finish p-1", host.next())
        assertTrue(host.events.isEmpty()) // paused exactly once
    }

    @Test
    fun aNewPutBeatsAStaleOne() {
        val host = TestHost()
        val server = server(host)
        val stale = pipe(server)
        stale.send(put("p-1", 1000))
        stale.expect("go")
        stale.output.write(data, 0, 300)
        stale.output.flush()
        Thread.sleep(200)

        val fresh = pipe(server)
        fresh.send(put("p-1", 1000))
        val offset = fresh.expect("go").getInt("offset")
        assertEquals("pause p-1", host.next())
        fresh.output.write(data, offset, 1000 - offset)
        fresh.output.flush()
        fresh.expect("saved")
        assertArrayEquals(data.copyOf(1000), host.done.getValue("p-1"))
        assertTrue(stale.closed())
    }

    @Test
    fun zeroBytesRefusalAndFinalFailure() {
        val host = TestHost()
        val server = server(host)
        val link = link(server, host)
        val pipe = pipe(server)
        pipe.send(put("p-0", 0, "../CON"))
        assertEquals(0, pipe.expect("go").getInt("offset"))
        assertEquals("Download/Trey/_CON", pipe.expect("saved").getString("where"))
        assertEquals(0, host.done.getValue("p-0").size)
        pipe.send(put("p-full", 10))
        assertEquals("full", pipe.expect("no").getString("why"))
        pipe.send(put("p-broken-disk", 10))
        pipe.expect("go")
        pipe.output.write(ByteArray(10))
        pipe.output.flush()
        val failed = link.expect("failed")
        assertEquals("p-broken-disk" to "full", failed.getString("id") to failed.getString("why"))
        assertTrue(pipe.closed())
    }

    @Test
    fun cancelStopsARunningPut() {
        val host = TestHost()
        val server = server(host)
        val link = link(server, host)
        val pipe = pipe(server)
        pipe.send(put("p-1", 1000))
        pipe.expect("go")
        link.send(msg("cancel", "id" to "p-1"))
        host.expect("pause p-1")
        assertEquals("cancelled p-1", host.next())
        assertTrue(pipe.closed())

        val other = pipe(server)
        other.send(put("p-2", 1000))
        other.expect("go")
        server.cancel("p-2")
        assertEquals("p-2", link.expect("cancel").getString("id"))
        assertTrue(other.closed())
    }

    @Test
    fun aSecondLinkReplacesTheFirst() {
        val host = TestHost()
        val server = server(host)
        val first = link(server, host)
        val second = Wire(server.boundPort)
        second.open("link")
        assertTrue(first.closed())
        ping(second)
        assertTrue(server.connected)
        assertTrue(host.events.toString(), host.events.isEmpty())
        server.cut()
        assertEquals("link false", host.next())
    }

    @Test
    fun forgetFromEitherSide() {
        val host = TestHost()
        val server = server(host)
        var link = link(server, host)
        server.forget()
        link.expect("forget")
        assertTrue(link.closed())
        assertNull(host.saved)
        Wire(server.boundPort).use { assertEquals("unpaired", it.open("link").getString("why")) }

        host.saved = Peer(laptopIdentity.pin, "LAPTOP")
        host.events.clear()
        link = link(server, host)
        link.send(msg("forget"))
        host.expect("forgot")
        host.expect("link false")
        assertNull(host.saved)
    }

    @Test
    fun badFramesCloseOnlyThatConnection() {
        val host = TestHost()
        val server = server(host)
        val good = link(server, host)
        val bad: List<(Wire) -> Unit> = listOf(
            { it.sendRaw(ByteArray(0), 4 * 1024 * 1024 + 1) },
            { it.sendRaw(ByteArray(0), -1) },
            { it.sendRaw(ByteArray(0), 0) },
            { it.sendRaw("not json".toByteArray()) },
            { it.sendRaw(("{\"t\":" + "[".repeat(100_000)).toByteArray()) },
            { it.send(msg("get", "id" to "../x", "offset" to 0)) },
            { it.send(msg("get", "id" to "s-1", "offset" to -1)) },
            { it.send(msg("get", "id" to "s-1", "offset" to "0")) },
            { it.send(put("p-1", -5)) },
        )
        for (send in bad) {
            pipe(server).use {
                send(it)
                assertTrue(it.closed())
            }
        }
        ping(good)
    }

    @Test
    fun strangersSendSmallFramesOnly() {
        val server = server()
        Wire(server.boundPort).use {
            val began = System.nanoTime()
            it.sendRaw(ByteArray(0), 4097)
            assertTrue(it.closed())
            assertTrue("closed only by the 10 s limit", System.nanoTime() - began < 5_000_000_000)
        }
    }

    @Test
    fun garbageAndIdleConnectionsDoNotHurt() {
        val host = TestHost()
        val server = server(host)
        val idle = Socket("127.0.0.1", server.boundPort)
        Socket("127.0.0.1", server.boundPort).use { it.getOutputStream().write(Random(2).nextBytes(5000)) }
        val many = List(40) { Socket("127.0.0.1", server.boundPort) }
        link(server, host).use { ping(it) }
        idle.soTimeout = 15_000
        assertEquals(-1, runCatching { idle.getInputStream().read() }.getOrDefault(-1))
        many.forEach { it.close() }
        idle.close()
    }

    @Test
    fun answersBroadcastsAndRestarts() {
        val host = TestHost()
        val server = server(host)
        fun ask(who: String): JSONObject? = DatagramSocket().use { socket ->
            socket.soTimeout = 1000
            val bytes = JSONObject().put("trey", 1).put("who", who).toString().toByteArray()
            socket.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName("127.0.0.1"), server.boundPort))
            val packet = DatagramPacket(ByteArray(512), 512)
            runCatching { socket.receive(packet) }.getOrNull()?.let { JSONObject(String(packet.data, 0, packet.length)) }
        }
        val reply = ask(laptopIdentity.id)!!
        assertEquals(phoneIdentity.id, reply.getString("id"))
        assertEquals(server.boundPort, reply.getInt("port"))
        assertFalse(reply.getBoolean("open"))
        assertNull(ask("0123456789abcdef"))
        server.udpEnabled = false
        assertNull(ask(laptopIdentity.id))
        server.udpEnabled = true
        server.stop()
        assertEquals(0, server.boundPort)
        server.start()
        link(server, host).close()
    }

    @Test
    fun takesTheNextPortWhenTaken() {
        val first = PhoneServer(TestHost(), phoneIdentity, 28_900).also { servers.add(it) }
        val second = PhoneServer(TestHost(), phoneIdentity, 28_900).also { servers.add(it) }
        first.start()
        second.start()
        assertTrue(second.boundPort in first.boundPort + 1..28_908)
    }
}
