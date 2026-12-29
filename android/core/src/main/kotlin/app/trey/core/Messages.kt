package app.trey.core

import org.json.JSONArray
import org.json.JSONObject
import java.util.Base64

internal const val FEATURE_TRANSFER_SHA256 = "transfer-sha256"

private fun base64(bytes: ByteArray) = Base64.getEncoder().encodeToString(bytes)

internal fun statusFrame(t: String, status: PhoneStatus, port: Int, name: String, app: String): JSONObject {
    val features = JSONArray().also { array ->
        status.features.forEach { array.put(it) }
        if (FEATURE_TRANSFER_SHA256 !in status.features) array.put(FEATURE_TRANSFER_SHA256)
    }
    return frame(t)
        .put("name", name)
        .put("app", app)
        .put("battery", status.battery ?: JSONObject.NULL)
        .put("charging", status.charging)
        .put("photos", status.photos)
        .put("port", port)
        .put("addrs", JSONArray().also { array -> status.addrs.forEach { array.put(it) } })
        .put("lacks", JSONArray().also { array -> status.lacks.forEach { array.put(it) } })
        .put("features", features)
        .put("quietForMs", maxOf(0L, status.quietForMs))
}

internal fun dataFrame(
    source: Source,
    size: Long,
    offset: Long,
    hash: String? = null,
    reset: Boolean = false,
): JSONObject = frame("data")
    .put("size", size)
    .put("mtime", source.mtime)
    .put("name", source.name)
    .put("mime", source.mime)
    .put("offset", offset)
    .also { json ->
        if (reset) json.put("reset", true)
        if (hash != null) json.put("hash", hash)
    }

internal fun goFrame(offset: Long, prefixSha256: String? = null): JSONObject = frame("go")
    .put("offset", offset)
    .also { json ->
        if (prefixSha256 != null) json.put("prefixSha256", prefixSha256)
    }

internal fun doneFrame(sha256: String): JSONObject = frame("done").put("sha256", sha256)

internal fun doneAbortedFrame(why: String = "changed"): JSONObject =
    frame("done").put("aborted", true).put("why", why)

internal fun offerFrame(offer: Offer): JSONObject {
    val json = frame("offer")
        .put("id", offer.id)
        .put("name", offer.name)
        .put("mime", offer.mime)
        .put("size", offer.size)
        .put("mtime", offer.mtime)
    offer.thumb?.let { json.put("thumb", base64(it)) }
    offer.batch?.let { json.put("batch", JSONObject().put("id", it.id).put("n", it.n).put("of", it.of)) }
    offer.how?.let { json.put("how", it) }
    if (offer.paste) json.put("paste", true)
    return json
}

internal fun textFrame(id: String, text: String, how: String, secret: Boolean = false, old: Boolean = false): JSONObject =
    frame("text")
        .put("id", id)
        .put("text", text)
        .put("how", how)
        .put("secret", if (secret) true else null)
        .put("old", if (old) true else null)

internal fun shotItems(shots: List<ShotInfo>): JSONArray {
    val items = JSONArray()
    for (s in shots) {
        items.put(
            JSONObject()
                .put("id", s.id)
                .put("name", s.name)
                .put("mime", s.mime)
                .put("size", s.size)
                .put("taken", s.taken)
                .put("w", s.w)
                .put("h", s.h)
                .put("ms", s.ms)
                .put("thumb", base64(s.thumb))
                .put("screen", if (s.screen) true else null),
        )
    }
    return items
}
