package app.trey.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AutoStartRulesTest {
    @Test
    fun classifiesOplusMakers() {
        for (maker in listOf("realme", "Realme", "OPPO", "OnePlus", " oneplus ")) {
            val copy = AutoStartRules.forDevice(maker)
            assertNotNull("expected copy for $maker", copy)
            assertEquals(AutoStartMaker.OPLUS, copy!!.maker)
            assertEquals("Auto launch", copy.title)
            assertEquals("Choose Battery usage, then Allow auto launch", copy.fallbackHint)
            assertTrue(copy.subtitle.contains("auto launch", ignoreCase = true))
        }
    }

    @Test
    fun classifiesXiaomiMakers() {
        for (maker in listOf("Xiaomi", "xiaomi", "Redmi", "POCO", " poco ")) {
            val copy = AutoStartRules.forDevice(maker)
            assertNotNull("expected copy for $maker", copy)
            assertEquals(AutoStartMaker.XIAOMI, copy!!.maker)
            assertEquals("Background autostart", copy.title)
            assertTrue(copy.subtitle.contains("background autostart", ignoreCase = true))
            assertTrue(copy.fallbackHint.isNotBlank())
        }
        assertEquals(AutoStartMaker.XIAOMI, AutoStartRules.classify("Xiaomi", "POCO"))
        assertEquals(AutoStartMaker.XIAOMI, AutoStartRules.classify("Generic", "Redmi"))
    }

    @Test
    fun classifiesVivoAndIqooMakers() {
        for (maker in listOf("vivo", "VIVO", "iQOO", "IQOO", " iqoo ")) {
            val copy = AutoStartRules.forDevice(maker)
            assertNotNull("expected copy for $maker", copy)
            assertEquals(AutoStartMaker.VIVO, copy!!.maker)
            assertEquals("Autostart", copy.title)
            assertTrue(copy.subtitle.contains("autostart", ignoreCase = true))
            assertTrue(copy.fallbackHint.isNotBlank())
        }
        assertEquals(AutoStartMaker.VIVO, AutoStartRules.classify("vivo", "iQOO"))
        assertEquals(AutoStartMaker.VIVO, AutoStartRules.classify("Generic", "iQOO"))
    }

    @Test
    fun classifiesSamsung() {
        for (maker in listOf("samsung", "Samsung", "SAMSUNG", " samsung ")) {
            val copy = AutoStartRules.forDevice(maker)
            assertNotNull("expected copy for $maker", copy)
            assertEquals(AutoStartMaker.SAMSUNG, copy!!.maker)
            assertEquals("Never sleeping apps", copy.title)
            assertEquals("Choose Battery, then Unrestricted", copy.fallbackHint)
            assertTrue(copy.subtitle.contains("sleeping apps", ignoreCase = true))
        }
    }

    @Test
    fun returnsNullForUnknownMakers() {
        for (maker in listOf("", "   ", "Google", "Motorola", "Nothing", "Sony", "HMD Global", "ASUS")) {
            assertNull("expected null for '$maker'", AutoStartRules.classify(maker))
            assertNull("expected null copy for '$maker'", AutoStartRules.forDevice(maker))
        }
        assertNull(AutoStartRules.forDevice("Google", "google"))
    }
}
