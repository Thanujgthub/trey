package app.trey.core.fake

import app.trey.core.Identity
import java.io.File
import java.security.KeyStore
import java.security.PrivateKey
import java.security.cert.X509Certificate

private const val PASSWORD = "trey00"

/** The identity kept in `dir`, made once with the JDK's own keytool. */
fun fakeIdentity(dir: File): Identity {
    dir.mkdirs()
    val store = File(dir, "identity.p12")
    if (!store.exists()) {
        val windows = System.getProperty("os.name").startsWith("Windows")
        val keytool = File(System.getProperty("java.home"), "bin/keytool" + if (windows) ".exe" else "")
        val log = File(dir, "keytool.log")
        val process = ProcessBuilder(
            keytool.path, "-genkeypair", "-alias", "trey", "-keyalg", "EC", "-groupname", "secp256r1",
            "-sigalg", "SHA256withECDSA", "-dname", "CN=Trey", "-startdate", "2020/01/01 00:00:00",
            "-validity", "29219", "-storetype", "PKCS12", "-keystore", store.path,
            "-storepass", PASSWORD, "-keypass", PASSWORD,
        ).redirectErrorStream(true).redirectOutput(log).start()
        check(process.waitFor() == 0) { "keytool failed: ${log.readText()}" }
        log.delete()
    }
    val keys = KeyStore.getInstance("PKCS12")
    store.inputStream().use { keys.load(it, PASSWORD.toCharArray()) }
    return Identity(
        keys.getCertificate("trey") as X509Certificate,
        keys.getKey("trey", PASSWORD.toCharArray()) as PrivateKey,
    )
}
