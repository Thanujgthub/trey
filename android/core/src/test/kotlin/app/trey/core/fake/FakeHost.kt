package app.trey.core.fake

import app.trey.core.FinalFailure
import app.trey.core.Offer
import app.trey.core.Opened
import app.trey.core.OutText
import app.trey.core.PairState
import app.trey.core.Peer
import app.trey.core.PhoneHost
import app.trey.core.PhoneStatus
import app.trey.core.Put
import app.trey.core.Receive
import app.trey.core.ShotInfo
import app.trey.core.Sink
import app.trey.core.Source
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.RandomAccessFile
import java.net.Inet4Address
import java.net.NetworkInterface
import java.security.MessageDigest

/** Sleeps so that the bytes taken stay under the rate; 0 means no limit. */
private class Pace(private val bytesPerSecond: Double) {
    private var next = System.nanoTime()

    @Synchronized
    fun take(count: Int) {
        if (bytesPerSecond <= 0) return
        next = maxOf(next, System.nanoTime()) + (count / bytesPerSecond * 1e9).toLong()
        val wait = next - System.nanoTime()
        if (wait > 1_000_000) Thread.sleep(wait / 1_000_000)
    }
}

class FakeHost(
    override val name: String,
    private val photosDir: File?,
    private val outDir: File,
    private val stateDir: File,
    megabytesPerSecond: Double,
    private val emit: (String) -> Unit,
) : PhoneHost {
    override val app = "fake-1.0.0"
    var battery = 80
    var photos = true
    var lacks = emptyList<String>()
    var onPairing: (PairState) -> Unit = {}

    private val down = Pace(megabytesPerSecond * 1_000_000)
    private val up = Pace(megabytesPerSecond * 1_000_000)
    private val stateFile = File(stateDir, "state.json")
    private val state = if (stateFile.exists()) JSONObject(stateFile.readText()) else JSONObject()
    private val cancelled = HashSet<String>()
    private val percent = HashMap<String, Long>()
    private val thumbs = HashMap<String, Thumb>()

    fun event(event: String, vararg fields: Pair<String, Any?>) {
        val json = JSONObject().put("event", event)
        fields.forEach { json.put(it.first, it.second) }
        emit(json.toString())
    }

    private fun map(key: String) = state.optJSONObject(key) ?: JSONObject().also { state.put(key, it) }

    private fun save() {
        stateDir.mkdirs()
        val temp = File(stateDir, "state.tmp")
        temp.writeText(state.toString())
        stateFile.delete()
        check(temp.renameTo(stateFile)) { "cannot write state" }
    }

    @Synchronized
    override fun peer(): Peer? = state.optJSONObject("peer")?.let { Peer(it.getString("pin"), it.getString("name")) }

    @Synchronized
    override fun savePeer(peer: Peer) {
        state.put("peer", JSONObject().put("pin", peer.pin).put("name", peer.name))
        save()
        event("paired", "name" to peer.name)
    }

    @Synchronized
    override fun forgetPeer() {
        state.remove("peer")
        save()
        event("forgotten")
    }

    override fun status() = PhoneStatus(battery, false, photos, addresses(), lacks)

    private fun addresses(): List<String> = NetworkInterface.getNetworkInterfaces().toList()
        .filter { it.isUp && !it.isLoopback }
        .flatMap { it.inetAddresses.toList() }
        .filterIsInstance<Inet4Address>()
        .mapNotNull { it.hostAddress }

    // Offers and texts

    @Synchronized
    fun addOffer(id: String, file: File): Offer {
        map("offers").put(id, file.absolutePath)
        save()
        return offerOf(id, file)
    }

    private fun thumb(file: File) = thumbs.getOrPut("${file.path}|${file.lastModified()}") { thumbOf(file) }

    private fun offerOf(id: String, file: File) = Offer(
        id, file.name, mimeOf(file), file.length(), file.lastModified(),
        if (isMedia(file)) thumb(file).jpeg else null,
    )

    @Synchronized
    override fun waitingOffers(): Sequence<Offer> {
        val offers = map("offers")
        return offers.keys().asSequence().toList()
            .map { it to File(offers.getString(it)) }
            .filter { it.second.isFile }
            .map { offerOf(it.first, it.second) }
            .asSequence()
    }

    @Synchronized
    fun addText(text: OutText) {
        map("texts").put(text.id, text.text)
        save()
    }

    @Synchronized
    override fun waitingTexts(): List<OutText> {
        val texts = map("texts")
        return texts.keys().asSequence().toList().map { OutText(it, texts.getString(it)) }
    }

    @Synchronized
    fun drop(id: String) {
        map("offers").remove(id)
        map("texts").remove(id)
        save()
    }

    @Synchronized
    fun cancel(id: String) {
        cancelled.add(id)
        drop(id)
        File(outDir, ".partial/$id").delete() // fails while still open; pause() deletes it then
    }

    // Sending

    override fun open(id: String, offset: Long): Opened {
        val path = synchronized(this) { map("offers").optString(id, "").ifEmpty { pathOfShot(id).orEmpty() } }
        val file = File(path)
        if (path.isEmpty() || !file.isFile) return Opened.No("gone")
        val reader = try {
            RandomAccessFile(file, "r").apply { seek(offset) }
        } catch (e: IOException) {
            return Opened.No("unreadable")
        }
        val initialSize = file.length()
        val initialMtime = file.lastModified()
        return Opened.Ready(object : Source {
            override val name = file.name
            override val mime = mimeOf(file)
            override val size = initialSize
            override val mtime = initialMtime

            override fun read(buffer: ByteArray): Int {
                val count = try {
                    reader.read(buffer)
                } catch (e: IOException) {
                    throw FinalFailure("unreadable", e)
                }
                if (count > 0) down.take(count)
                return count
            }

            override fun unchanged(): Boolean =
                file.isFile && file.length() == initialSize && file.lastModified() == initialMtime

            override fun close() = reader.close()
        })
    }

    override fun sent(id: String, done: Long, size: Long) = progress("sending", id, done, size)

    override fun delivered(id: String) {
        drop(id)
        event("delivered", "id" to id)
    }

    @Synchronized
    private fun progress(event: String, id: String, done: Long, size: Long) {
        val now = if (size == 0L) 100 else done * 100 / size
        val last = percent[id]
        if (last == null || now / 10 != last / 10 || now == 100L) {
            event(event, "id" to id, "percent" to now)
            percent[id] = now
        }
        if (now == 100L) percent.remove(id)
    }

    // Receiving

    @Synchronized
    override fun receive(put: Put): Receive {
        val already = map("finished").optString(put.id, "")
        if (already.isNotEmpty()) return Receive.Saved(already)
        cancelled.remove(put.id)
        val part = File(outDir, ".partial/${put.id}")
        part.parentFile.mkdirs()
        if (part.length() > put.size) part.delete()
        val offset = part.length()
        val stream = try {
            FileOutputStream(part, true)
        } catch (e: IOException) {
            return Receive.No("unwritable")
        }
        return Receive.Go(offset, object : Sink {
            override fun write(buffer: ByteArray, count: Int) {
                try {
                    stream.write(buffer, 0, count)
                } catch (e: IOException) {
                    throw FinalFailure("unwritable", e)
                }
                up.take(count)
            }

            override fun finish(): String {
                stream.close()
                return keep(put, part)
            }

            override fun pause() {
                stream.close()
                if (synchronized(this@FakeHost) { put.id in cancelled }) part.delete()
                event("paused", "id" to put.id, "bytes" to part.length())
            }

            override fun readPrefix(offset: Long, onChunk: (ByteArray, Int) -> Unit): Boolean {
                if (offset == 0L) return true
                if (!part.isFile || part.length() < offset) return false
                return try {
                    part.inputStream().use { input ->
                        val buf = ByteArray(1 shl 16)
                        var left = offset
                        while (left > 0L) {
                            val want = minOf(buf.size.toLong(), left).toInt()
                            val read = input.read(buf, 0, want)
                            if (read < 0) return false
                            onChunk(buf, read)
                            left -= read
                        }
                    }
                    true
                } catch (_: IOException) {
                    false
                }
            }

            override fun discard() {
                runCatching { stream.close() }
                part.delete()
            }
        })
    }

    private fun keep(put: Put, part: File): String {
        val folder = File(outDir, put.dir)
        folder.mkdirs()
        var target = File(folder, put.name)
        val dot = put.name.lastIndexOf('.').takeIf { it > 0 } ?: put.name.length
        var n = 0
        while (target.exists()) {
            n++
            target = File(folder, "${put.name.take(dot)} ($n)${put.name.drop(dot)}")
        }
        if (!part.renameTo(target)) throw FinalFailure("unwritable")
        target.setLastModified(put.mtime)
        val digest = MessageDigest.getInstance("SHA-256")
        target.inputStream().use { input ->
            val buffer = ByteArray(1 shl 18)
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                digest.update(buffer, 0, count)
            }
        }
        synchronized(this) {
            map("finished").put(put.id, target.absolutePath)
            save()
        }
        val hash = digest.digest().joinToString("") { "%02x".format(it.toInt() and 0xff) }
        event("saved", "id" to put.id, "path" to target.absolutePath, "sha256" to hash)
        return target.absolutePath
    }

    override fun received(id: String, done: Long, size: Long) = progress("receiving", id, done, size)

    override fun text(id: String, text: String, how: String, secret: Boolean) =
        event("text", "id" to id, "text" to text, "how" to how, "secret" to secret)

    override fun picture(data: ByteArray, mime: String) = event("picture", "mime" to mime, "size" to data.size)

    override fun ring(on: Boolean) = event("ring", "on" to on)

    // Camera roll

    private fun list(key: String): List<String> =
        state.optJSONArray(key)?.let { array -> List(array.length()) { array.getString(it) } }.orEmpty()

    private fun shotNumber(file: File): Int {
        val numbers = map("roll")
        val path = file.absolutePath
        if (!numbers.has(path)) {
            numbers.put(path, numbers.length() + 1)
            save()
        }
        return numbers.getInt(path)
    }

    private fun pathOfShot(id: String): String? {
        val numbers = map("roll")
        return numbers.keys().asSequence().firstOrNull { "m-${numbers.getInt(it)}" == id && it !in list("gone") }
    }

    private fun rollFiles(): List<File> {
        val gone = list("gone").toSet()
        return (photosDir?.listFiles().orEmpty().toList() + list("added").map { File(it) })
            .map { it.absoluteFile }
            .distinct()
            .filter { it.isFile && isMedia(it) && it.path !in gone }
    }

    private fun shotOf(file: File): ShotInfo {
        val thumb = thumb(file)
        return ShotInfo(
            "m-${shotNumber(file)}", file.name, mimeOf(file), file.length(), file.lastModified(),
            thumb.w, thumb.h, 0, thumb.jpeg,
        )
    }

    @Synchronized
    override fun shots(before: Long?, limit: Int): List<ShotInfo> = (if (photos) rollFiles() else emptyList())
        .filter { before == null || it.lastModified() < before }
        .sortedByDescending { it.lastModified() }
        .take(limit)
        .map { shotOf(it) }

    @Synchronized
    fun addShot(file: File): ShotInfo {
        val path = file.absolutePath
        state.put("added", JSONArray(list("added") + path))
        state.put("gone", JSONArray(list("gone") - path))
        save()
        return shotOf(file.absoluteFile)
    }

    @Synchronized
    fun removeShot(id: String): Boolean {
        val path = pathOfShot(id) ?: return false
        state.put("gone", JSONArray(list("gone") + path))
        save()
        return true
    }

    // Events

    override fun failed(id: String, why: String) {
        drop(id)
        event("failed", "id" to id, "why" to why)
    }

    override fun cancelled(id: String) {
        cancel(id)
        event("cancelled", "id" to id)
    }

    override fun linkChanged(connected: Boolean) = event("link", "up" to connected)

    override fun pairing(state: PairState) {
        when (state) {
            PairState.Closed -> event("pairing", "state" to "closed")
            PairState.Looking -> event("pairing", "state" to "looking")
            is PairState.Compare -> event(
                "pairing", "state" to "compare", "laptop" to state.laptop, "code" to state.code, "saidYes" to state.saidYes,
            )
            is PairState.Failed -> event("pairing", "state" to "failed", "why" to state.why)
        }
        onPairing(state)
    }

    override fun log(line: String) = event("log", "line" to line)
}
