package app.trey.core

import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.Socket
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket

internal const val MAX_FRAME = 4 shl 20
private const val MAX_STRANGER_FRAME = 4 shl 10
private const val MAX_NUMBER = 1L shl 50
private val ID = Regex("[A-Za-z0-9-]{1,64}")

internal fun isValidId(value: String): Boolean = ID.matches(value)

internal class BadFrame(what: String) : IOException("bad frame: $what")

/** One accepted TLS connection; frames and raw bytes share its one buffered stream. */
internal class Conn(private val raw: Socket) {
    private lateinit var socket: SSLSocket
    private lateinit var input: DataInputStream
    private lateinit var output: DataOutputStream
    lateinit var peerPin: String
        private set

    fun handshake(context: SSLContext) {
        raw.tcpNoDelay = true
        socket = context.socketFactory.createSocket(raw, raw.inetAddress.hostAddress, raw.port, true) as SSLSocket
        socket.useClientMode = false
        socket.needClientAuth = true
        socket.enabledProtocols = socket.supportedProtocols.filter { it == "TLSv1.3" || it == "TLSv1.2" }.toTypedArray()
        socket.startHandshake()
        peerPin = pinOf(socket.session.peerCertificates[0])
        input = DataInputStream(BufferedInputStream(socket.inputStream))
        output = DataOutputStream(BufferedOutputStream(socket.outputStream, 1 shl 16))
    }

    var timeout: Int
        get() = raw.soTimeout
        set(value) {
            raw.soTimeout = value
        }

    /** Anybody on the network can send the first frames, so those stay small until the pin is known to be right. */
    var trusted = false

    fun read(): JSONObject {
        val length = input.readInt()
        if (length !in 1..(if (trusted) MAX_FRAME else MAX_STRANGER_FRAME)) throw BadFrame("length")
        val body = ByteArray(length)
        input.readFully(body)
        return try {
            JSONObject(String(body, Charsets.UTF_8))
        } catch (e: Exception) {
            throw BadFrame("json")
        }
    }

    /** False if the frame is too big to be sent. */
    @Synchronized
    fun send(json: JSONObject): Boolean {
        val body = json.toString().toByteArray(Charsets.UTF_8)
        if (body.size > MAX_FRAME) return false
        output.writeInt(body.size)
        output.write(body)
        output.flush()
        return true
    }

    fun readBody(buffer: ByteArray, at: Int, length: Int): Int = input.read(buffer, at, length)

    fun writeBody(buffer: ByteArray, count: Int) = output.write(buffer, 0, count)

    fun writeBody(buffer: ByteArray, offset: Int, count: Int) = output.write(buffer, offset, count)

    fun flush() = output.flush()

    @Volatile private var killed = false

    /** Asked by long work that does not touch the connection, so that it ends with it. */
    val isClosed: Boolean get() = killed || raw.isClosed

    /** Safe from any thread: closes the plain socket, so nothing can block on TLS. */
    fun kill() {
        killed = true
        try {
            raw.close()
        } catch (_: IOException) {
        }
    }

    /** Only for the thread that reads this connection. */
    fun close() {
        try {
            if (::socket.isInitialized && !raw.isClosed) socket.close()
        } catch (_: IOException) {
        }
        kill()
    }
}

internal fun frame(t: String): JSONObject = JSONObject().put("t", t)

internal fun JSONObject.str(key: String): String = opt(key) as? String ?: throw BadFrame(key)

internal fun JSONObject.num(key: String): Long {
    val value = when (val v = opt(key)) {
        is Int -> v.toLong()
        is Long -> v
        else -> throw BadFrame(key)
    }
    if (value !in 0..MAX_NUMBER) throw BadFrame(key)
    return value
}

internal fun JSONObject.id(key: String = "id"): String {
    val value = str(key)
    if (!ID.matches(value)) throw BadFrame(key)
    return value
}
