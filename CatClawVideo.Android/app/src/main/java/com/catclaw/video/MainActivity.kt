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
        // 命令行自检
        //   订阅链路：--es selftest <订阅地址>
        //   批量扫描：--es sub <订阅地址>
        //   spider  ：--es spider <jar地址> --es csp <类名，如 PianDan>
        //   播放验证：--es playurl <直链> [--es playref <referer>]
        intent?.getStringExtra("playurl")?.takeIf { it.isNotBlank() }?.let { url ->
            SelfTest.runPlayTest(
                url,
                intent?.getStringExtra("playref"),
                intent?.getStringExtra("playua"),
            )
        }
        intent?.getStringExtra("sub")?.takeIf { it.isNotBlank() }?.let { SelfTest.runSweep(it) }
        intent?.getStringExtra("spider")?.takeIf { it.isNotBlank() }?.let { jarUrl ->
            val csp = intent?.getStringExtra("csp")?.takeIf { it.isNotBlank() } ?: "PianDan"
            SelfTest.runSpider(jarUrl, csp, intent?.getStringExtra("ext"))
        }
        intent?.getStringExtra("selftest")?.takeIf { it.isNotBlank() }?.let { SelfTest.run(it) }
        setContent {
            CatClawTheme {
                CatClawNavHost()
            }
        }
    }

    override fun onResume() {
        super.onResume()
        // 前台 Activity 登记：加固包网盘对话框靠它判断 UI 能力
        CurrentActivityHolder.set(this)
        // Guard 系 jar 需要当前前台 Activity 才能弹对话框
        try {
            com.github.catvod.crawler.SpiderApi.setCurrentActivity(this)
        } catch (_: Throwable) {
        }
    }

    override fun onPause() {
        // 不在这里 clear：切后台时 jar 仍可能需要 Activity（如继续播放后的配置回调）。
        // 真正的弱引用由 GC 兜底；只在销毁时清理。
        super.onPause()
    }

    override fun onDestroy() {
        CurrentActivityHolder.set(null)
        super.onDestroy()
    }
}
