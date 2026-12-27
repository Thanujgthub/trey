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
