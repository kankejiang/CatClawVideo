plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.kotlin.serialization) apply false
    // Python 爬虫运行时（TVBox python flavor 同款；17.2 支持 AGP 9.5）
    id("com.chaquo.python") version "17.2.0" apply false
}
