package app.trey.core

import org.junit.Assert.assertTrue
import org.junit.Test

private const val TOTAL = 512L shl 20
private const val CHUNK = 256 shl 10

/** 512 MB each way over loopback, bytes made and dropped in memory. */
class ThroughputTest {
    private class Bulk : PhoneHost by TestHost() {
        override fun open(id: String, offset: Long): Opened = Opened.Ready(object : Source {
            private var left = TOTAL
            override val name = "big"
            override val mime = "x/y"
            override val size = TOTAL
            override val mtime = 1L
            override fun read(buffer: ByteArray): Int {
                if (left == 0L) return -1
                val count = minOf(buffer.size.toLong(), left).toInt()
                left -= count
                return count
            }
            override fun close() {}
        })

        override fun receive(put: Put): Receive = Receive.Go(
            0,
            object : Sink {
                override fun write(buffer: ByteArray, count: Int) {}
                override fun finish() = "nowhere"
                override fun pause() {}
            },
        )
    }

    private fun rate(start: Long) = TOTAL / 1e6 / ((System.nanoTime() - start) / 1e9)

    @Test
    fun throughput() {
        val server = PhoneServer(Bulk(), phoneIdentity, 0)
        server.start()
        try {
            Wire(server.boundPort).use { pipe ->
                pipe.open("pipe")
                val buffer = ByteArray(CHUNK)

                // The first round only warms the JIT up; the second one is measured.
                repeat(2) { round ->
                    var start = System.nanoTime()
                    pipe.send(msg("get", "id" to "s-1", "offset" to 0))
                    pipe.expect("data")
                    var left = TOTAL
                    while (left > 0) {
                        val count = pipe.input.read(buffer, 0, minOf(left, CHUNK.toLong()).toInt())
                        check(count > 0)
                        left -= count
                    }
                    val down = rate(start)

                    start = System.nanoTime()
                    pipe.send(msg("put", "id" to "p-1", "name" to "a", "mime" to "x/y", "size" to TOTAL, "mtime" to 1))
                    pipe.expect("go")
                    repeat((TOTAL / CHUNK).toInt()) { pipe.output.write(buffer) }
                    pipe.expect("saved")
                    val up = rate(start)

                    if (round == 0) return@repeat
                    println("THROUGHPUT phone to laptop %.0f MB/s, laptop to phone %.0f MB/s".format(down, up))
                    assertTrue("get $down MB/s", down >= 100)
                    assertTrue("put $up MB/s", up >= 100)
                }
            }
        } finally {
            server.stop()
        }
    }
}
