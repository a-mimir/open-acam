import java.util.Properties
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
}

/**
 * Release signing key, kept out of the repository: android/keystore.properties (storeFile, storePassword,
 * keyAlias, keyPassword) or the OPENACAM_KEYSTORE_* environment variables (CI). Without it, release builds
 * are unsigned.
 */
val releaseKey: Map<String, String>? = run {
    val file = rootProject.file("keystore.properties")
    val values = if (file.exists()) {
        Properties().apply { file.inputStream().use(::load) }.let { props -> props.stringPropertyNames().associateWith(props::getProperty) }
    } else {
        mapOf(
            "storeFile" to System.getenv("OPENACAM_KEYSTORE_FILE"),
            "storePassword" to System.getenv("OPENACAM_KEYSTORE_PASSWORD"),
            "keyAlias" to System.getenv("OPENACAM_KEY_ALIAS"),
            "keyPassword" to System.getenv("OPENACAM_KEY_PASSWORD"),
        ).filterValues { it != null }.mapValues { it.value!! }
    }
    values.takeIf { it.keys.containsAll(listOf("storeFile", "storePassword", "keyAlias", "keyPassword")) }
}

android {
    namespace = "dev.openacam"
    compileSdk = 35

    defaultConfig {
        applicationId = "dev.openacam"
        minSdk = 29
        targetSdk = 35
        // Keep versionName equal to <Version> in pc/Directory.Build.props; installer/build.ps1 checks it.
        versionCode = 1
        versionName = "0.1.0"
    }

    signingConfigs {
        if (releaseKey != null) {
            create("release") {
                storeFile = file(releaseKey.getValue("storeFile"))
                storePassword = releaseKey.getValue("storePassword")
                keyAlias = releaseKey.getValue("keyAlias")
                keyPassword = releaseKey.getValue("keyPassword")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        viewBinding = true
        buildConfig = true
    }

    androidResources {
        // Generates the locale config from res/values-* so Android 13+ lists the app languages in system settings.
        generateLocaleConfig = true
    }

    // The in-app language picker needs every language installed, so bundles must not split by language.
    bundle {
        language {
            enableSplit = false
        }
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.appcompat)
    implementation(libs.androidx.preference)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.material)
    implementation(libs.kotlinx.coroutines.android)

    testImplementation(libs.junit)
    testImplementation(libs.org.json)
}
