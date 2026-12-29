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
        versionCode = 5
        versionName = "1.3.0"
    }
    // Outside the repository on purpose; without it release builds are unsigned.
    val keys = file("Keys/release.properties").takeIf { it.isFile }?.let { source ->
        Properties().apply { source.inputStream().use(::load) }
    }
    if (keys != null) signingConfigs.create("release") {
        storeFile = file(keys.getProperty("storeFile"))
        storePassword = keys.getProperty("storePassword")
        keyAlias = keys.getProperty("keyAlias")
        keyPassword = keys.getProperty("keyPassword")
    }
    buildTypes {
        release {
            signingConfig = signingConfigs.findByName("release")
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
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
