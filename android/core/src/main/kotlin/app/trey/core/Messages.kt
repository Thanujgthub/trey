package app.trey.core

import org.json.JSONArray
import org.json.JSONObject
import java.util.Base64

private fun base64(bytes: ByteArray) = Base64.getEncoder().encodeToString(bytes)

internal fun statusFrame(t: String, status: PhoneStatus, port: Int): JSONObject = frame(t)
    .put("battery", status.battery ?: JSONObject.NULL)
    .put("charging", status.charging)
    .put("photos", status.photos)
    .put("port", port)
    .put("addrs", JSONArray().also { array -> status.addrs.forEach { array.put(it) } })
    .put("lacks", JSONArray().also { array -> status.lacks.forEach { array.put(it) } })

internal fun offerFrame(offer: Offer): JSONObject {
    val json = frame("offer")
        .put("id", offer.id)
        .put("name", offer.name)
        .put("mime", offer.mime)
        .put("size", offer.size)
        .put("mtime", offer.mtime)
    offer.thumb?.let { json.put("thumb", base64(it)) }
    offer.batch?.let { json.put("batch", JSONObject().put("id", it.id).put("n", it.n).put("of", it.of)) }
    return json
}

internal fun textFrame(id: String, text: String, how: String, secret: Boolean = false): JSONObject =
    frame("text").put("id", id).put("text", text).put("how", how).put("secret", if (secret) true else null)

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
