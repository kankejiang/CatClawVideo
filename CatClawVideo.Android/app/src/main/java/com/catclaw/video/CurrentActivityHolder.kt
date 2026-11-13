package com.catclaw.video

import android.app.Activity
import java.lang.ref.WeakReference

/**
 * 前台 Activity 持有者。
 *
 * <p>Guard 系加固包的「云盘配置」对话框需要 Activity token —— jar 内部会
 * `instanceof Activity` 判断当前有没有 UI 能力。MAUI 版是把 Activity 绑进
 * `Init` 的 Context 字段；Kotlin 版用弱引用在这里维护一份。</p>
 */
object CurrentActivityHolder {

    private var ref: WeakReference<Activity>? = null

    fun set(activity: Activity?) {
        ref = if (activity == null) null else WeakReference(activity)
    }

    fun get(): Activity? = ref?.get()

    fun clear() {
        ref = null
    }
}
