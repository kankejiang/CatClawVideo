package com.catclaw.video

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.catclaw.video.ui.CatClawNavHost
import com.catclaw.video.ui.theme.CatClawTheme

class MainActivity : ComponentActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        // 命令行自检：adb shell am start -n ... --es selftest <订阅地址>
        intent?.getStringExtra("selftest")?.takeIf { it.isNotBlank() }?.let { SelfTest.run(it) }
        setContent {
            CatClawTheme {
                CatClawNavHost()
            }
        }
    }

    override fun onResume() {
        super.onResume()
        // Guard 系 jar 需要当前前台 Activity 才能弹对话框
        try {
            com.github.catvod.crawler.SpiderApi.setCurrentActivity(this)
        } catch (_: Throwable) {
        }
    }
}
