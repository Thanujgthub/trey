import java.io.File
import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.compose.compiler)
}

android {
    namespace = "app.trey"
    compileSdk = 36

    defaultConfig {
        applicationId = "app.trey"
        minSdk = 29
        targetSdk = 36
        versionCode = 7
        versionName = "1.4.1"
    }
    // Keys/release.properties outside the repository on purpose; without any key release builds are unsigned, or debug-signed with -Ptrey.debugSign.
    val envStore = System.getenv("TREY_STORE_FILE")?.takeIf { it.isNotEmpty() }
    val props = System.getenv("TREY_SIGNING_PROPS")?.takeIf { it.isNotEmpty() }?.let(::File)
        ?: rootProject.projectDir.resolve("../../Keys/release.properties")
    val keys = props.takeIf { envStore == null && it.isFile }?.let { source ->
        Properties().apply { source.inputStream().use(::load) }
    }
    if (envStore != null) signingConfigs.create("release") {
        // A relative path is meant from the repository's root.
        storeFile = rootProject.projectDir.parentFile.resolve(envStore)
        storePassword = System.getenv("TREY_STORE_PASSWORD")
        keyAlias = System.getenv("TREY_KEY_ALIAS")
        keyPassword = System.getenv("TREY_KEY_PASSWORD")
    } else if (keys != null) signingConfigs.create("release") {
        // A relative path is meant from where release.properties lies.
        storeFile = props.absoluteFile.resolveSibling(keys.getProperty("storeFile"))
        storePassword = keys.getProperty("storePassword")
        keyAlias = keys.getProperty("keyAlias")
        keyPassword = keys.getProperty("keyPassword")
    }
    buildTypes {
        release {
            signingConfig = signingConfigs.findByName("release")
                ?: signingConfigs.getByName("debug").takeIf { providers.gradleProperty("trey.debugSign").isPresent }
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
        create("usbTest") {
            initWith(getByName("release"))
            isDebuggable = false
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            applicationIdSuffix = ".usbtest"
            signingConfig = signingConfigs.getByName("debug")
            matchingFallbacks += "release"
        }
        // To install from a file manager: without the notification listener, which Play Protect in India refuses.
        create("hand") {
            initWith(getByName("release"))
            matchingFallbacks += "release"
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures { compose = true }
}

dependencies {
    implementation(project(":core"))
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.foundation)
    implementation(libs.compose.animation)
    implementation(libs.compose.material3)
    implementation(libs.androidx.core)
    implementation(libs.androidx.activity)
    implementation(libs.androidx.lifecycle)
}
