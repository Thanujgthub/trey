package app.trey.core

import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress

/** Answers "where is the phone" broadcasts. `answer` returns null to stay silent. */
internal class Discovery(port: Int, private val answer: (who: String) -> JSONObject?, private val log: (String) -> Unit) {
    private val socket = DatagramSocket(InetSocketAddress(InetAddress.getByName("0.0.0.0"), port))
    private class Window(var start: Long, var count: Int)
    private val senders = HashMap<InetAddress, Window>()

    init {
        daemon("trey-udp") { listen() }
    }

    private fun listen() {
        val packet = DatagramPacket(ByteArray(512), 512)
        while (!socket.isClosed) {
            try {
                packet.length = 512
                socket.receive(packet)
                if (!allowed(packet.address)) continue
                val ask = JSONObject(String(packet.data, 0, packet.length, Charsets.UTF_8))
                if (ask.opt("trey") != 1) continue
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

    private fun allowed(sender: InetAddress): Boolean {
        val now = System.nanoTime()
        if (senders.size > 256) senders.clear()
        val window = senders.getOrPut(sender) { Window(now, 0) }
        if (now - window.start >= 1_000_000_000L) {
            window.start = now
            window.count = 0
        }
        return ++window.count <= 5
    }

    fun close() = socket.close()
}
