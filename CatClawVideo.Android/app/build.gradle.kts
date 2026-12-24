import java.io.FileInputStream
import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
    id("com.chaquo.python")
}

val keystorePropertiesFile = rootProject.file("keystore.properties")
val keystoreProperties = Properties().apply {
    if (keystorePropertiesFile.exists()) {
        FileInputStream(keystorePropertiesFile).use { load(it) }
    }
}

android {
    namespace = "com.catclaw.video"
    // Compose BOM 2026.09 的 animation-core 1.12.1 要求 compileSdk >= 37。
    // 本机 SDK 平台目录是 android-37.0 / android-37.2 形式（带小版本），
    // 必须同时指定 compileSdkMinor，否则 AGP 会去找不存在的 android-37。
    compileSdk = 37
    compileSdkMinor = 2

    defaultConfig {
        // 与 MAUI 版刻意区分：MAUI 版是 com.catclaw.video(.debug)，
        // Kotlin 版用 com.catclaw.video.kt，否则两者会互相覆盖安装
        // （实测覆盖后 MAUI 版的 files/ 运行期产物被清空）。
        applicationId = "com.catclaw.video.kt"
        minSdk = 26
        targetSdk = 36
        versionCode = 15
        versionName = "0.5.2"
    }

    // 按 ABI 分开出包：64 位（arm64-v8a）与 32 位（armeabi-v7a）各一个 APK，
    // 不再产出同时含两套 .so 的通用包（0.5.2 通用包约 77 MB）。
    // 用 productFlavor 而不是 splits：Chaquopy 要求 ndk.abiFilters，而它与 splits 的
    // ABI filter 互斥；Chaquopy 会读取每个 flavor 自己的 ndk.abiFilters。
    // ChaquoPy 3.11 与 QuickJS 都支持 armeabi-v7a；内置 Node.js 猫源运行时也补齐了
    // arm64-v8a / armeabi-v7a 两份 libnode 与自研桥接库，两个包都能跑猫源。
    flavorDimensions += "abi"
    productFlavors {
        create("arm64") {
            dimension = "abi"
            ndk {
                abiFilters += "arm64-v8a"
            }
        }
        create("arm32") {
            dimension = "abi"
            ndk {
                abiFilters += "armeabi-v7a"
            }
        }
    }

    signingConfigs {
        if (keystorePropertiesFile.exists()) {
            create("release") {
                storeFile = rootProject.file(keystoreProperties.getProperty("storeFile"))
                storePassword = keystoreProperties.getProperty("storePassword")
                keyAlias = keystoreProperties.getProperty("keyAlias")
                keyPassword = keystoreProperties.getProperty("keyPassword")
            }
        }
    }

    buildTypes {
        debug {
            applicationIdSuffix = ".debug"
            versionNameSuffix = "-debug"
        }
        release {
            // 不裁剪：爬虫 jar 依赖 DexClassLoader 动态加载 + 反射，裁剪会删掉反射可达类型
            isMinifyEnabled = false
            isShrinkResources = false
            if (keystorePropertiesFile.exists()) {
                signingConfig = signingConfigs.getByName("release")
            }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    packaging {
        resources.excludes += "/META-INF/{AL2.0,LGPL2.1}"
        // 压缩 APK 里的 .so（安装时解压）：Python/lxml 等原生库体积大，
        // 不压缩时 24MB 直接进安装包；压缩后能省 10MB 左右。
        jniLibs.useLegacyPackaging = true
    }

    // Java 爬虫桩（Spider/SpiderApi/App/AppManager/DexExporter 等 10 个）已复制进本模块
    // src/main/java/com/...，与 MAUI 版保持同源；这样构建不依赖 MAUI 目录结构。
}

// 直接复用 TVBoxOSC python flavor 的 Chaquopy 配置与 pyramid 运行时。
// Python 脚本源（type=3 + .py）由 PythonLoader/PythonSpider 驱动。
chaquopy {
    defaultConfig {
        // 3.11 及以下才提供 armeabi-v7a（老电视）；3.12+ 只有 64 位
        version = "3.11"
        buildPython(
            "${System.getProperty("user.home")}\\AppData\\Local\\Programs\\Python\\Python311\\python.exe",
        )
        pip {
            // 与 TVBoxOSC pyramid/build.gradle 保持一致
            install("lxml")
            // ujson / jsonpath 没有可用的 Android 轮子，已在 src/main/python 内直接内置
            install("pyquery")
            install("requests")
            install("cachetools")
            install("pycryptodome")
            install("beautifulsoup4")
        }
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.compose.material.icons.extended)
    implementation(libs.androidx.navigation.compose)
    debugImplementation(libs.androidx.compose.ui.tooling)
    implementation(libs.androidx.compose.ui.tooling.preview)

    implementation(libs.kotlinx.serialization.json)
    implementation(libs.okhttp)
    implementation(libs.gson)
    implementation(libs.coil.compose)

    // 爬虫桩引用的 org.json（Android 内置的是精简实现，这里用标准 org.json）
    implementation("org.json:json:20240303")

    // Guard 系爬虫的扫码登录直接引用 com.google.zxing.* 生成二维码
    implementation("com.google.zxing:core:3.5.3")

    // QuickJS 脚本爬虫（对齐 TVBox 的 js 源）
    implementation("wang.harlon.quickjs:wrapper-android:2.1.0")
    implementation("wang.harlon.quickjs:wrapper-java:2.1.0")
    implementation("org.jsoup:jsoup:1.18.3")
    // assrt 字幕包可能是 rar，需要本地解包后交给播放器
    implementation("com.github.junrar:junrar:7.5.5")
    // 局域网推送页（手机扫码打开）
    implementation("org.nanohttpd:nanohttpd:2.3.1")

    // 本地 jar：okhttp3/okio（Spider.client() 用）、thunder（迅雷 SDK 的 Java 层）
    implementation(fileTree("libs") { include("*.jar") })

    // 播放器：Media3 ExoPlayer + HLS（与 MAUI 版一致）
    implementation(libs.androidx.media3.exoplayer)
    implementation(libs.androidx.media3.exoplayer.hls)
    implementation(libs.androidx.media3.ui)

    testImplementation("junit:junit:4.13.2")
}
