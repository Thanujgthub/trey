package app.trey.core

import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

internal fun daemon(name: String, body: () -> Unit): Thread =
    Thread(body, name).apply {
        isDaemon = true
        start()
    }

/** Runs tasks one after another on a daemon thread that goes away when idle. */
internal fun serialExecutor(name: String) =
    ThreadPoolExecutor(1, 1, 10, TimeUnit.SECONDS, LinkedBlockingQueue<Runnable>()) { task ->
        Thread(task, name).apply { isDaemon = true }
    }.apply { allowCoreThreadTimeOut(true) }

internal fun timerExecutor() =
    ScheduledThreadPoolExecutor(1) { task -> Thread(task, "trey-timer").apply { isDaemon = true } }.apply {
        removeOnCancelPolicy = true
        setKeepAliveTime(10, TimeUnit.SECONDS)
        allowCoreThreadTimeOut(true)
    }
