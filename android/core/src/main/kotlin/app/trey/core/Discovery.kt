package app.trey.core

import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress

private const val MAX_PER_SECOND = 20
internal val DISCOVERY_FALLBACK_PORTS = 28739..28747

private fun bindDiscoverySocket(primaryPort: Int, fallbackPorts: IntRange): DatagramSocket {
    val candidates = ArrayList<Int>(1 + (fallbackPorts.last - fallbackPorts.first + 1).coerceAtLeast(0))
    candidates.add(primaryPort)
    for (p in fallbackPorts) {
        if (p != primaryPort) candidates.add(p)
    }
    var last: IOException? = null
    for (candidate in candidates) {
        try {
            return DatagramSocket(InetSocketAddress(InetAddress.getByName("0.0.0.0"), candidate))
        } catch (e: IOException) {
            last = e
        }
    }
    throw last ?: IOException("no udp port")
}

/** Answers "where is the phone" broadcasts. `answer` returns null to stay silent. */
internal class Discovery(
    port: Int,
    private val answer: (who: String) -> JSONObject?,
    private val log: (String) -> Unit,
    fallbackPorts: IntRange = DISCOVERY_FALLBACK_PORTS,
) {
    private val socket = bindDiscoverySocket(port, fallbackPorts)
    private class Window(var start: Long, var count: Int)
    private val senders = HashMap<InetAddress, Window>()

    val boundPort: Int get() = if (socket.isClosed) 0 else socket.localPort

    init {
        daemon("trey-udp") { listen() }
    }

    private fun listen() {
        val packet = DatagramPacket(ByteArray(512), 512)
        while (!socket.isClosed) {
            try {
                packet.length = 512
                socket.receive(packet)
                val ask = JSONObject(String(packet.data, 0, packet.length, Charsets.UTF_8))
                if (ask.optInt("trey") != 1) continue
                if (!allowed(packet.address)) continue
                val reply = answer(ask.opt("who") as? String ?: continue) ?: continue
                val bytes = reply.toString().toByteArray(Charsets.UTF_8)
                socket.send(DatagramPacket(bytes, bytes.size, packet.socketAddress))
            } catch (e: IOException) {
                if (!socket.isClosed) log("udp: ${e.javaClass.simpleName}")
            } catch (e: Exception) {
                // not one of ours
            }
        }
    }

    internal fun allowed(sender: InetAddress): Boolean {
        val now = System.nanoTime()
        if (senders.size > 256) senders.clear()
        val window = senders.getOrPut(sender) { Window(now, 0) }
        if (now - window.start >= 1_000_000_000L) {
            window.start = now
            window.count = 0
        }
        return ++window.count <= MAX_PER_SECOND
    }

    fun close() = socket.close()
}
