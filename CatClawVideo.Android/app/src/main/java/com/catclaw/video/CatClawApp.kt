package com.catclaw.video

import android.app.Application
import android.content.Context

/**
 * 应用入口。
 *
 * <p>同时承担 TVBox 兼容层的宿主注入：Guard 系爬虫 jar 会反射
 * `com.github.tvbox.osc.base.App.getInstance()` 取 Application 单例，
 * 再拿 `getCurrentActivity()` 弹网盘配置对话框。这里把真实 Application 交过去。</p>
 */
class CatClawApp : Application() {

    override fun onCreate() {
        super.onCreate()
        instance = this
        try {
            com.github.tvbox.osc.base.App.attachHost(this)
        } catch (_: Throwable) {
            // 兼容层缺失不阻塞启动（仅影响 Guard 系网盘的配置对话框）
        }
    }

    companion object {
        lateinit var instance: CatClawApp
            private set

        fun context(): Context = instance
    }
}
