package app.trey.core

import app.trey.core.fake.fakeIdentity
import org.json.JSONObject
import org.junit.Assert.assertEquals
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.util.Base64
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLSocket

private val scratch = File("build/scratch/test-identity")
val phoneIdentity: Identity by lazy { fakeIdentity(File(scratch, "phone")) }
val laptopIdentity: Identity by lazy { fakeIdentity(File(scratch, "laptop")) }
val strangerIdentity: Identity by lazy { fakeIdentity(File(scratch, "stranger")) }

fun b64(bytes: ByteArray): String = Base64.getEncoder().encodeToString(bytes)
fun msg(t: String, vararg fields: Pair<String, Any>): JSONObject =
    JSONObject().put("t", t).also { json -> fields.forEach { json.put(it.first, it.second) } }

/** One TLS connection from the laptop side. */
class Wire(port: Int, identity: Identity = laptopIdentity) : Closeable {
    private val socket = (identity.tlsContext().socketFactory.createSocket("127.0.0.1", port) as SSLSocket).apply {
        soTimeout = 20_000
        tcpNoDelay = true
        startHandshake()
    }
    val input = DataInputStream(BufferedInputStream(socket.inputStream))
    val output = DataOutputStream(socket.outputStream)

    fun send(json: JSONObject) = sendRaw(json.toString().toByteArray())

    fun sendRaw(body: ByteArray, length: Int = body.size) {
        val frame = ByteArrayOutputStream()
        DataOutputStream(frame).writeInt(length)
        frame.write(body)
        output.write(frame.toByteArray())
        output.flush()
    }

    fun read(): JSONObject {
        val body = ByteArray(input.readInt())
        input.readFully(body)
        return JSONObject(String(body))
    }

    fun expect(t: String): JSONObject = read().also { assertEquals(it.toString(), t, it.getString("t")) }

    fun bytes(count: Int): ByteArray = ByteArray(count).also { input.readFully(it) }

    /** True if the phone closes the connection without sending anything more. */
    fun closed(): Boolean = try {
        input.read() < 0
    } catch (e: java.net.SocketTimeoutException) {
        false
    } catch (e: java.io.IOException) {
        true
    }

    fun open(role: String, vararg fields: Pair<String, Any>): JSONObject {
        send(msg("open", "v" to 1, "as" to role, "name" to "LAPTOP", "app" to "1.0.0", *fields))
        return read()
    }

    override fun close() = socket.close()
}

open class TestHost(paired: Boolean = true) : PhoneHost {
    override val name = "Test phone"
    override val app = "1.0.0"

    @Volatile var saved: Peer? = if (paired) Peer(laptopIdentity.pin, "LAPTOP") else null

    @Volatile var battery = 50
    val events = LinkedBlockingQueue<String>()
    val pairStates = LinkedBlockingQueue<PairState>()
    val offers = CopyOnWriteArrayList<Offer>()

    @Volatile var beforeOffer: () -> Unit = {}
    val texts = CopyOnWriteArrayList<OutText>()
    val files = HashMap<String, ByteArray>()
    val parts = HashMap<String, ByteArrayOutputStream>()
    val done = HashMap<String, ByteArray>()
    var shotCount = 0

    fun next(): String = events.poll(10, TimeUnit.SECONDS) ?: error("no event")

    fun expect(event: String) {
        while (true) if (next() == event) return
    }

    fun nextPair(): PairState = pairStates.poll(10, TimeUnit.SECONDS) ?: error("no pairing state")

    override fun peer() = saved
    override fun savePeer(peer: Peer) {
        saved = peer
    }
    override fun forgetPeer() {
        saved = null
        events.add("forgot")
    }
    @Volatile var lacks = emptyList<String>()
    override fun status() = PhoneStatus(battery, false, true, listOf("192.168.1.2"), lacks)
    override fun waitingOffers(): Sequence<Offer> = offers.asSequence().onEach { beforeOffer() }
    override fun waitingTexts(): List<OutText> = texts

    override fun open(id: String, offset: Long): Opened {
        val data = files[id] ?: return Opened.No("gone")
        return Opened.Ready(object : Source {
            private var at = offset.toInt()
            override val name = "file.bin"
            override val mime = "application/octet-stream"
            override val size = data.size.toLong()
            override val mtime = 1798400000000L
            override fun read(buffer: ByteArray): Int {
                if (at >= data.size) return -1
                val count = minOf(buffer.size, data.size - at)
                System.arraycopy(data, at, buffer, 0, count)
                at += count
                return count
            }
            override fun close() {}
        })
    }

    override fun sent(id: String, done: Long, size: Long) {}
    override fun delivered(id: String) {
        events.add("delivered $id")
    }

    @Synchronized
    override fun receive(put: Put): Receive {
        done[put.id]?.let { return Receive.Saved("done/${put.id}") }
        if (put.id == "p-full") return Receive.No("full")
        val part = parts.getOrPut(put.id) { ByteArrayOutputStream() }
        return Receive.Go(
            part.size().toLong(),
            object : Sink {
                override fun write(buffer: ByteArray, count: Int) {
                    if (put.id == "p-broken-disk") throw FinalFailure("full")
                    part.write(buffer, 0, count)
                }
                override fun finish(): String {
                    done[put.id] = part.toByteArray()
                    events.add("finish ${put.id}")
                    return "Download/Trey/${put.name}"
                }
                override fun pause() {
                    events.add("pause ${put.id}")
                }
            },
        )
    }

    override fun received(id: String, done: Long, size: Long) {}
    override fun text(id: String, text: String, how: String, secret: Boolean) {
        events.add("text $id $text $how" + if (secret) " secret" else "")
    }

    override fun picture(data: ByteArray, mime: String) {
        events.add("picture $mime ${data.size}")
    }

    override fun ring(on: Boolean) {
        events.add("ring $on")
    }

    override fun shots(before: Long?, limit: Int): List<ShotInfo> = List(minOf(limit, shotCount)) {
        ShotInfo("m-$it", "$it.jpg", "image/jpeg", 1, 1000L - it, 1, 1, 0, byteArrayOf(1))
    }

    override fun failed(id: String, why: String) {
        events.add("failed $id $why")
    }
    override fun cancelled(id: String) {
        events.add("cancelled $id")
    }
    override fun linkChanged(connected: Boolean) {
        events.add("link $connected")
    }
    override fun pairing(state: PairState) {
        pairStates.add(state)
    }
    override fun log(line: String) {}
}
