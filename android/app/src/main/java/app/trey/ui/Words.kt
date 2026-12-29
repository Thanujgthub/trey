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

// Slower than that it is a heap of tiny files: their count says more.
private fun rate(bytes: Long) = when {
    bytes >= 1_000_000 -> ", ${bytes / 1_000_000} MB/s"
    bytes >= 100_000 -> ", ${bytes / 1000} KB/s"
    else -> ""
}

fun BarItem.fraction(): Float = if (size > 0) (done.toFloat() / size).coerceIn(0f, 1f) else 0f

/** More than three files sent in one move are one thing on the bar. */
fun things(items: List<BarItem>): List<List<BarItem>> = items.groupBy(BarItem::thing).values.toList()

/** The id of what this belongs to on the bar: a batch or itself. */
val BarItem.thing: String get() = batch.takeIf { of > 3 } ?: id

private val BarItem.over get() = state == ItemState.Done || state == ItemState.Failed

// The phone learns of the laptop's files one by one, the laptop said how many there will be.
private fun List<BarItem>.total() = if (all { it.over }) size else maxOf(size, first().of)

fun List<BarItem>.title(): String = when {
    total() == 1 || first().of <= 3 -> first().name
    else -> count(total())
}

fun List<BarItem>.count(n: Int): String = when {
    all { it.kind == Kind.Photo } -> "$n photos"
    all { it.kind == Kind.Video } -> "$n videos"
    else -> "$n files"
}

fun List<BarItem>.fraction(): Float =
    if (size == 1 && first().of <= 3) first().fraction()
    else sumOf { if (it.over) 1.0 else it.fraction().toDouble() }.toFloat() / total()

fun List<BarItem>.status(connected: Boolean, now: Long): String {
    if (total() == 1 || first().of <= 3) return first().status(connected, now)
    val failed = count { it.state == ItemState.Failed }
    val done = count { it.state == ItemState.Done }
    val waiting = firstOrNull { it.state == ItemState.Waiting }
    return when {
        any { it.state == ItemState.Moving } -> "$done of ${total()}" + rate(maxOf { it.bytesPerSecond })
        waiting != null -> if (connected && done > 0) "$done of ${total()}" else waiting.status(connected, now)
        failed > 0 -> "$failed of $size failed"
        else -> first().status(connected, now)
    }
}

fun BarItem.status(connected: Boolean, now: Long): String = when (state) {
    ItemState.Waiting -> when {
        connected -> "Up next"
        direction == Direction.ToLaptop -> "Goes when the laptop is back"
        else -> "Comes when the laptop is back"
    }
    ItemState.Moving -> "${(fraction() * 100).toInt()}%" + rate(bytesPerSecond)
    ItemState.Done -> (if (direction == Direction.FromLaptop) "From laptop, " else "On laptop, ") + ago(at, now)
    ItemState.Failed -> when (why) {
        "gone" -> if (direction == Direction.ToLaptop) "Could not read this file" else "No longer on the laptop"
        "unreadable" -> "Could not read this file"
        "folder-large" -> "This folder is too large to archive"
        "folder-name" -> "This folder contains a name that is unsafe to archive"
        "unwritable" -> "Could not save this file"
        // Without a uri it never left: the copy did not fit here.
        "full" -> if (direction == Direction.ToLaptop && uri != null) "The laptop disk is full" else "This phone is full"
        "denied" -> "Trey needs photo access"
        "old" -> "Update Trey on your laptop"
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
