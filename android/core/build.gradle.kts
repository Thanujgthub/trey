plugins {
    alias(libs.plugins.kotlin.jvm)
}

// Pure JVM on purpose: the whole phone side of the protocol runs and is tested on the laptop, without Android.
kotlin { jvmToolchain(17) }

dependencies {
    compileOnly(libs.json) // Android ships org.json itself
    testImplementation(libs.json)
    testImplementation(libs.junit)
}

// The desktop "fake phone": core, its test-only main, Kotlin and org.json in one runnable jar.
tasks.register<Jar>("fakePhoneJar") {
    archiveFileName = "fake-phone.jar"
    manifest { attributes("Main-Class" to "app.trey.core.fake.FakePhone") }
    from(sourceSets.main.get().output)
    from(sourceSets.test.get().output) { include("app/trey/core/fake/**") }
    val libraries = configurations.testRuntimeClasspath.get()
        .filter { it.name.startsWith("kotlin-") || it.name.startsWith("json-") || it.name.startsWith("annotations-") }
    from(libraries.map { zipTree(it) }) { exclude("META-INF/**", "module-info.class") }
    duplicatesStrategy = DuplicatesStrategy.EXCLUDE
}
