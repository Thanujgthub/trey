package app.trey.core

import app.trey.core.fake.FakeHost
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import kotlin.random.Random

/** The fake phone's own logic: files on disk, camera roll, state that survives a restart. */
class FakePhoneTest {
    private val root = File("build/scratch/fake-test")

    private fun host() = FakeHost("Fake", File(root, "photos"), File(root, "out"), File(root, "state"), 2.0) {}

    @Test
    fun filesOffersAndCameraRoll() {
        root.deleteRecursively()
        val photo = File(root, "photos/a.jpg").apply { parentFile.mkdirs() }
        photo.writeBytes(byteArrayOf(1, 2, 3))
        val data = Random(3).nextBytes(1_000_000)

        val first = host()
        first.savePeer(Peer(laptopIdentity.pin, "LAPTOP"))
        val server = PhoneServer(first, phoneIdentity, 0)
        server.start()
        try {
            Wire(server.boundPort).use { pipe ->
                pipe.open("pipe")
                val started = System.nanoTime()
                repeat(2) { n ->
                    pipe.send(msg("put", "id" to "p-$n", "name" to "r.bin", "dir" to "d", "mime" to "x/y", "size" to data.size, "mtime" to 1_798_400_000_000L))
                    pipe.expect("go")
                    pipe.output.write(data)
                    pipe.output.flush()
                    pipe.expect("saved")
                }
                assertTrue("rate limit ignored", System.nanoTime() - started > 800_000_000)
                assertArrayEquals(data, File(root, "out/d/r.bin").readBytes())
                assertArrayEquals(data, File(root, "out/d/r (1).bin").readBytes())

                val shot = first.shots(null, 10).single()
                pipe.send(msg("get", "id" to shot.id, "offset" to 1))
                pipe.expect("data")
                assertArrayEquals(byteArrayOf(2, 3), pipe.bytes(2))
            }
        } finally {
            server.stop()
        }
        first.addOffer("s-1", photo)

        val again = host()
        assertEquals("LAPTOP", again.peer()?.name)
        assertEquals("s-1", again.waitingOffers().single().id)
        assertEquals("m-1", again.shots(null, 10).single().id)
        assertTrue(again.receive(Put("p-0", "r.bin", "d", "x/y", 1, 1, null)) is Receive.Saved)
        assertTrue(again.removeShot("m-1"))
        assertTrue(again.shots(null, 10).isEmpty())
    }
}
