package app.trey.core.fake

import app.trey.core.Opened
import app.trey.core.OutText
import app.trey.core.PairState
import app.trey.core.PhoneServer
import app.trey.core.Source
import java.io.File
import java.io.PrintStream
import java.util.UUID

private const val USAGE = "usage: java -jar fake-phone.jar [--port N] [--name TEXT] [--photos DIR] " +
    "[--out DIR] [--state DIR] [--pair] [--rate MBPS]"

object FakePhone {
    @JvmStatic
    fun main(args: Array<String>) {
        System.setProperty("java.awt.headless", "true")
        val out = PrintStream(System.out, true, "UTF-8")
        val options = HashMap<String, String>()
        var i = 0
        while (i < args.size) {
            val key = args[i]
            if (key == "--pair") {
                options[key] = ""
                i++
            } else if (key in setOf("--port", "--name", "--photos", "--out", "--state", "--rate") && i + 1 < args.size) {
                options[key] = args[i + 1]
                i += 2
            } else {
                System.err.println(USAGE)
                return
            }
        }
        val stateDir = File(options["--state"] ?: "fake-phone-state").absoluteFile
        val host = FakeHost(
            options["--name"] ?: "Fake phone",
            options["--photos"]?.let { File(it).absoluteFile },
            File(options["--out"] ?: "fake-phone-received").absoluteFile,
            stateDir,
            options["--rate"]?.toDouble() ?: 0.0,
        ) { line -> synchronized(out) { out.println(line) } }
        val identity = fakeIdentity(stateDir)
        val server = PhoneServer(host, identity, options["--port"]?.toInt() ?: 28739)
        if ("--pair" in options) {
            host.onPairing = { if (it is PairState.Compare && !it.saidYes) server.answerPairing(true) }
        }
        server.start()
        host.event("listening", "port" to server.boundPort, "pin" to identity.pin)
        if ("--pair" in options) server.openPairing()

        System.`in`.bufferedReader(Charsets.UTF_8).forEachLine { line ->
            val command = line.trim().substringBefore(' ')
            val rest = line.trim().substringAfter(' ', "").trim()
            try {
                run(command, rest, server, host)
            } catch (e: Exception) {
                host.event("error", "command" to command, "message" to e.toString())
            }
        }
        // stdin closed without `quit` (started in the background): keep serving.
        Thread.currentThread().join()
    }

    private fun fileSource(file: File, offset: Long): Opened = Opened.Ready(object : Source {
        private val input = file.inputStream().also { it.skip(offset) }
        override val name = file.name
        override val mime = mimeOf(file)
        override val size = file.length()
        override val mtime = file.lastModified()
        override fun read(buffer: ByteArray) = input.read(buffer)
        override fun close() = input.close()
    })

    private fun existing(path: String): File =
        File(path.removeSurrounding("\"")).absoluteFile.also { require(it.isFile) { "no such file: $it" } }

    private fun run(command: String, rest: String, server: PhoneServer, host: FakeHost) {
        when (command) {
            "" -> Unit
            "pair" -> server.openPairing()
            "yes" -> server.answerPairing(true)
            "no" -> server.answerPairing(false)
            "offer" -> {
                val offer = host.addOffer("s-${UUID.randomUUID()}", existing(rest))
                host.event("offered", "id" to offer.id)
                server.offer(offer)
            }
            "text" -> {
                val text = OutText("t-${UUID.randomUUID()}", rest)
                host.addText(text)
                host.event("offered", "id" to text.id)
                server.text(text)
            }
            "copy" -> server.copy(rest)
            "secret" -> server.copy(rest, secret = true)
            "copypic" -> {
                val file = existing(rest)
                val offer = host.addOffer("s-${UUID.randomUUID()}", file)
                // Built like any offer, but never repeated.
                host.drop(offer.id)
                server.offerCopy(offer, { fileSource(file, it) }, {})
            }
            "code" -> host.event("code", "sent" to server.code(rest, "Fake bank", "Messages"))
            "quiet" -> server.ring(false)
            "lacks" -> {
                host.lacks = rest.split(',').filter { it.isNotEmpty() }
                server.statusChanged()
            }
            "shot" -> {
                val shot = host.addShot(existing(rest))
                host.event("shot", "id" to shot.id)
                server.shotsAdded(listOf(shot))
            }
            "gone" -> if (host.removeShot(rest)) server.shotsGone(listOf(rest)) else error("no such shot: $rest")
            "battery" -> {
                host.battery = rest.toInt()
                server.statusChanged()
            }
            "photos" -> {
                require(rest == "on" || rest == "off") { "photos on|off" }
                host.photos = rest == "on"
                server.statusChanged()
            }
            "cut" -> server.cut()
            "cancel" -> {
                server.cancel(rest)
                host.cancel(rest)
            }
            "forget" -> server.forget()
            "status" -> host.event(
                "status", "port" to server.boundPort, "connected" to server.connected,
                "paired" to host.peer()?.name, "battery" to host.battery, "photos" to host.photos,
            )
            "quit" -> {
                server.stop()
                kotlin.system.exitProcess(0)
            }
            else -> host.event("error", "command" to command, "message" to "unknown command")
        }
    }
}
