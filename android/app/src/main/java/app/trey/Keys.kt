package app.trey

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import app.trey.core.Identity
import java.security.GeneralSecurityException
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.Signature
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Calendar
import java.util.TimeZone
import javax.security.auth.x500.X500Principal

private const val STORE = "AndroidKeyStore"
private const val ALIAS = "trey"

/** The phone's identity. Slow the first time, so never on the main thread. */
object Keys {
    /** [created] runs when there was no key that works and a new one was made. */
    fun identity(created: () -> Unit): Identity {
        val store = KeyStore.getInstance(STORE).apply { load(null) }
        // The key store can fail for a moment, right after a restart for one. A new key would end the pairing.
        var last: Exception? = null
        repeat(5) {
            try {
                return read(store) ?: made(store, created)
            } catch (e: Exception) {
                last = e
                Thread.sleep(1000)
            }
        }
        // Only a key that is really broken is replaced. Anything else may pass, and the next start tries again.
        last?.takeIf { it !is GeneralSecurityException }?.let { throw it }
        runCatching { store.deleteEntry(ALIAS) }
        return made(store, created)
    }

    private fun made(store: KeyStore, created: () -> Unit): Identity {
        create()
        created()
        return read(store)!!
    }

    /** Null when there is none yet. */
    private fun read(store: KeyStore): Identity? {
        val key = store.getKey(ALIAS, null) as? PrivateKey ?: return null
        val certificate = store.getCertificate(ALIAS) as? X509Certificate ?: return null
        // A key that cannot sign (restored or damaged) is worth nothing.
        Signature.getInstance("NONEwithECDSA").run {
            initSign(key)
            update(ByteArray(32))
            sign()
        }
        return Identity(certificate, key)
    }

    private fun create() {
        fun day(year: Int, month: Int, day: Int) = Calendar.getInstance(TimeZone.getTimeZone("UTC"))
            .apply { clear(); set(year, month, day) }.time
        val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
            .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
            // Conscrypt signs the TLS handshake with NONE.
            .setDigests(
                KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256,
                KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512,
            )
            .setCertificateSubject(X500Principal("CN=Trey"))
            .setCertificateNotBefore(day(2020, Calendar.JANUARY, 1))
            .setCertificateNotAfter(day(2099, Calendar.DECEMBER, 31))
            .build()
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, STORE).apply { initialize(spec) }.generateKeyPair()
    }
}
