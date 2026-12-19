plugins {
    id("com.android.application")
}

android {
    namespace = "net.argus.mobile"
    compileSdk = 34

    defaultConfig {
        applicationId = "net.argus.mobile"
        minSdk = 24
        targetSdk = 34
        versionCode = 1
        versionName = "2.1.0"
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}
