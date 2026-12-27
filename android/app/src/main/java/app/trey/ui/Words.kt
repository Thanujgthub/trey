package app.trey.ui

import android.text.format.DateUtils
import app.trey.BarItem
import app.trey.Direction
import app.trey.ItemState
import app.trey.Kind
import app.trey.R
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

fun ago(at: Long, now: Long): String {
    val minutes = (now - at) / 60_000
    return when {
        minutes < 1 -> "just now"
        minutes < 60 -> "$minutes min"
        DateUtils.isToday(at) || minutes < 6 * 60 -> "${minutes / 60} h"
        DateUtils.isToday(at + DateUtils.DAY_IN_MILLIS) -> "yesterday"
        else -> day(at, "d MMM")
    }
}

fun day(at: Long, pattern: String): String = SimpleDateFormat(pattern, Locale.ENGLISH).format(Date(at))

fun length(ms: Long): String {
    val s = (ms + 500) / 1000
    return if (s >= 3600) String.format(Locale.ROOT, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60)
    else String.format(Locale.ROOT, "%d:%02d", s / 60, s % 60)
}

private fun speed(bytes: Long) = when {
    bytes >= 1_000_000 -> "${bytes / 1_000_000} MB/s"
    else -> "${bytes / 1000} KB/s"
}

fun BarItem.fraction(): Float = if (size > 0) (done.toFloat() / size).coerceIn(0f, 1f) else 0f

fun BarItem.status(connected: Boolean, now: Long): String = when (state) {
    ItemState.Waiting -> if (connected) "Waiting" else "Goes when the laptop is back"
    ItemState.Moving -> "${(fraction() * 100).toInt()}%" + if (bytesPerSecond > 0) ", ${speed(bytesPerSecond)}" else ""
    ItemState.Done -> (if (direction == Direction.FromLaptop) "From laptop, " else "On laptop, ") + ago(at, now)
    ItemState.Failed -> when (why) {
        "gone" -> if (direction == Direction.ToLaptop) "Could not read this file" else "No longer on the laptop"
        "unreadable" -> "Could not read this file"
        "unwritable" -> "Could not save this file"
        "full" -> if (direction == Direction.ToLaptop) "The laptop disk is full" else "This phone is full"
        "denied" -> "Trey needs photo access"
        else -> "Did not go through"
    }
}

val Kind.icon: Int
    get() = when (this) {
        Kind.Photo -> R.drawable.ic_image
        Kind.Video -> R.drawable.ic_video
        Kind.Audio -> R.drawable.ic_music
        Kind.File -> R.drawable.ic_file_text
        Kind.Text -> R.drawable.ic_type
        Kind.Link -> R.drawable.ic_link
    }
