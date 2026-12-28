package app.trey.core

import org.json.JSONObject
import java.io.IOException
import java.nio.ByteBuffer
import java.security.SecureRandom
import java.util.Base64
import java.util.concurrent.Callable
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit

fun pairCode(pinL: ByteArray, pinP: ByteArray, nonceL: ByteArray, nonceP: ByteArray): String {
    val digest = sha256("trey pair v1".toByteArray(), byteArrayOf(0), pinL, pinP, nonceL, nonceP)
    val number = ByteBuffer.wrap(digest).int.toLong() and 0xffffffffL
    return (number % 1_000_000).toString().padStart(6, '0')
}

private fun unhex(hex: String) = ByteArray(hex.length / 2) { hex.substring(it * 2, it * 2 + 2).toInt(16).toByte() }

private fun bytes32(text: String): ByteArray {
    val bytes = try {
        Base64.getDecoder().decode(text)
    } catch (e: IllegalArgumentException) {
        throw BadFrame("base64")
    }
    if (bytes.size != 32) throw BadFrame("base64")
    return bytes
}

/** The pairing screen. All state changes, host callbacks and owner answers run on one thread. */
internal class Pairing(
    private val host: PhoneHost,
    private val identity: Identity,
    private val timer: ScheduledExecutorService,
    private val paired: (pin: String) -> Unit,
) {
    private class Attempt(val conn: Conn, val laptop: String) {
        var code: String? = null
        var saidYes = false
        var gotYes = false
    }

    private val thread = serialExecutor("trey-pair")

    @Volatile var open = false
        private set
    private var current: Attempt? = null
    private var failures = 0

    private fun post(task: () -> Unit) = thread.execute {
        try {
            task()
        } catch (e: Throwable) {
            host.log("pairing: ${e.javaClass.simpleName}")
        }
    }

    /** Asked on the pairing thread, so a peer that is just being saved is seen. */
    fun isPaired(pin: String): Boolean = thread.submit(Callable { host.peer()?.pin == pin }).get()

    fun openScreen() = post {
        open = true
        failures = 0
        if (current == null) host.pairing(PairState.Looking)
    }

    fun closeScreen() = post {
        val attempt = current
        if (!open && attempt == null) return@post
        current = null
        open = false
        attempt?.let {
            trySend(it, frame("no"))
            it.conn.kill()
        }
        host.pairing(PairState.Closed)
    }

    fun answer(yes: Boolean) = post {
        val attempt = current ?: return@post
        val code = attempt.code ?: return@post
        if (attempt.saidYes) return@post
        if (!yes) {
            trySend(attempt, frame("no"))
            fail(attempt, "refused")
            return@post
        }
        attempt.saidYes = true
        // Saved before our yes leaves: the laptop dials the link the moment it has both.
        if (attempt.gotYes) succeed(attempt) else host.pairing(PairState.Compare(attempt.laptop, code, true))
        trySend(attempt, frame("yes"))
    }

    private fun trySend(attempt: Attempt, json: JSONObject) {
        try {
            attempt.conn.send(json)
        } catch (_: IOException) {
        }
    }

    private fun theirYes(attempt: Attempt) {
        if (current !== attempt) return
        attempt.gotYes = true
        if (attempt.saidYes) succeed(attempt)
    }

    private fun succeed(attempt: Attempt) {
        host.savePeer(Peer(attempt.conn.peerPin, attempt.laptop))
        current = null
        open = false
        paired(attempt.conn.peerPin)
        host.pairing(PairState.Closed)
    }

    private fun fail(attempt: Attempt, why: String) {
        if (current !== attempt) return
        current = null
        attempt.conn.kill()
        // It came without a pairing screen, so it leaves without one.
        if (!open) return host.pairing(PairState.Closed)
        // Not reported as Closed: the screen still offers to try again, and that opens it.
        if (why != "timeout" && ++failures >= 3) open = false
        host.pairing(PairState.Failed(why))
    }

    /** Runs on the connection's own thread; it only reads and hands events to the pairing thread. */
    fun serve(conn: Conn, hello: JSONObject) {
        val commit = bytes32(hello.str("commit"))
        val attempt = Attempt(conn, hello.str("name").take(64))
        val refusal = thread.submit(
            Callable {
                when {
                    // The paired laptop asks only when it has forgotten this phone, and must not find the door shut.
                    !open && host.peer()?.pin != conn.peerPin -> "closed"
                    current != null -> "busy"
                    else -> {
                        current = attempt
                        ""
                    }
                }
            },
        ).get()
        if (refusal.isNotEmpty()) {
            conn.send(frame("refuse").put("why", refusal))
            return
        }
        val deadline = timer.schedule({ post { fail(attempt, "timeout") } }, 120, TimeUnit.SECONDS)
        var why = "broken"
        try {
            val nonceP = ByteArray(32).also { SecureRandom().nextBytes(it) }
            conn.send(frame("pair").put("name", host.name).put("nonce", Base64.getEncoder().encodeToString(nonceP)))
            val reveal = conn.read()
            if (reveal.str("t") == "no") {
                why = "no"
                return
            }
            if (reveal.str("t") != "pair") return
            val nonceL = bytes32(reveal.str("nonce"))
            if (!sha256(nonceL).contentEquals(commit)) return
            val code = pairCode(unhex(conn.peerPin), unhex(identity.pin), nonceL, nonceP)
            conn.timeout = 0 // the 120 s deadline governs from here
            post {
                if (current === attempt) {
                    attempt.code = code
                    host.pairing(PairState.Compare(attempt.laptop, code, false))
                }
            }
            while (true) {
                when (conn.read().str("t")) {
                    "yes" -> post { theirYes(attempt) }
                    "no" -> {
                        why = "no"
                        return
                    }
                }
            }
        } finally {
            deadline.cancel(false)
            post { fail(attempt, why) }
        }
    }
}
