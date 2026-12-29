package app.trey.core

import org.junit.Assert.assertEquals
import org.junit.Test

class FindsTest {
    @Test
    fun codes() {
        val table = listOf(
            "482913 is your OTP for txn of Rs.1,250.00 at AMAZON on card ending 1234. Do not share it." to "482913",
            "Dear Customer, OTP for login is 987654. Valid till 15:45. -SBI" to "987654",
            "G-123456 is your Google verification code." to "123456",
            "WhatsApp code: 123-456. Don't share this code with others" to "123456",
            "Use 123 456 to verify your Instagram account." to "123456",
            "Your Swiggy verification code is 8372" to "8372",
            "1234 is your one time password to login to Ola. Call 12025550100 for help." to "1234",
            "कोड 482913 / आपका OTP 482913 है" to "482913",
            "Your code is 4\u20638\u20632\u20639\u20631\u20633" to "482913",
            "Share OTP 4821 with the delivery agent for order 8372" to "4821",
            "Your OTP is 2580, valid for 10 minutes" to "2580",
            "Rs 2500 debited from a/c XX1234 on 28-12-26. Avl bal Rs 10,000.00" to null,
            "Your Swiggy order 8372 is out for delivery" to null,
            "Never share your OTP with anyone. Call 12025550101 for help." to null,
            "Never share your OTP. Call 0000 0000 0000" to null,
            "Your PIN code 560001 has been updated" to null,
            "Meeting code: abc-defg-hij" to null,
            "Flat 50% off! Use code SAVE50" to null,
            "2026-12-28 15:45 backup finished" to null,
            "Your password was changed on December 28, 2026" to null,
            "Your password was changed on 28 December 2026" to null,
            "Password changed: Dec 28, 2026" to null,
            "Your password was changed. © 2026 Google LLC" to null,
            "Your code, valid until 28 December 2026: 482913" to "482913",
            "OTP sent for your payment of Rs 4999" to null,
            "Verify your number +1 202 555 0102" to null,
            "" to null,
        )
        for ((text, code) in table) assertEquals(text, code, codeIn(text))
    }

    @Test
    fun paymentApps() {
        for (name in listOf(
            "com.phonepe.app", "com.bankofbaroda.mconnect", "in.org.npci.upiapp", "com.x.upi", "com.x.bhimupi",
            "com.IndianBank.IndOASIS", "com.Version1",
            "com.google.android.apps.walletnfcrel",
            "com.epifi.paisa",
            "org.altruist.BajajExperia",
            "com.enstage.wibmo.hdfc",
            "com.dreamplug.androidapp",
            "com.mobikwik_new",
            "com.freecharge.android",
            "com.slice",
            "com.jupiter",
            "com.naviapp",
            "com.csam.icici.bank.imobile",
            "com.sbi.lotusintouch",
            "com.axis.mobile",
            "com.kotak.bank.mobile",
        )) {
            assertEquals(name, true, paymentApp(name))
        }
        for (name in listOf("in.amazon.mShop.android.shopping", "com.whatsapp", "app.trey", "com.coupious")) {
            assertEquals(name, false, paymentApp(name))
        }
    }
}
