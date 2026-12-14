import java.util.Properties

plugins {
    id("com.android.application")
}

// One version for the whole of DeviceMaster: the major of <Version> in Directory.Build.props.
val dmMajor: Int = Regex("<Version>(\\d+)\\.")
    .find(rootProject.file("../Directory.Build.props").readText())
    ?.groupValues?.get(1)?.toInt()
    ?: error("No <Version> in Directory.Build.props")

// Release signing key, kept outside the repo. A device-owner app can only be updated with the
// key it was first installed with, so every build that goes onto a tablet uses this key.
// Path: -PkioskSigning=<file> or $DEVICEMASTER_KIOSK_SIGNING; the file is a properties file with
// storeFile, storePassword, keyAlias, keyPassword.
val signingFile: File? = (findProperty("kioskSigning") as String? ?: System.getenv("DEVICEMASTER_KIOSK_SIGNING"))
    ?.let { File(it) }?.takeIf { it.isFile }

android {
    namespace = "io.github.elliotborst.devicemaster.kiosk"
    compileSdk = 36

    defaultConfig {
        applicationId = "io.github.elliotborst.devicemaster.kiosk"
        minSdk = 30
        targetSdk = 36
        versionCode = dmMajor
        versionName = dmMajor.toString()
    }

    signingConfigs {
        if (signingFile != null) {
            val p = Properties().apply { signingFile.inputStream().use { load(it) } }
            create("release") {
                storeFile = File(signingFile.parentFile, p.getProperty("storeFile"))
                storePassword = p.getProperty("storePassword")
                keyAlias = p.getProperty("keyAlias")
                keyPassword = p.getProperty("keyPassword")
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
        buildConfig = true
    }
}

dependencies {
    testImplementation("junit:junit:4.13.2")
}
