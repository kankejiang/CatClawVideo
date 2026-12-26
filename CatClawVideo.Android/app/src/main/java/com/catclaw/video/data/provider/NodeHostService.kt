package com.catclaw.video.data.provider

import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.IBinder
import android.os.Process
import android.util.Log
import java.io.File

/**
 * 在独立进程（`android:process=":node"`）里跑 libnode。
 *
 * <p>为什么要单独开进程：libnode 是**进程内嵌**的（`node::Start` 走 JNI），
 * 32 位电视上 V8 一旦在 native 层 abort/segv，整个进程直接消失，Java 侧连栈都抓不到
 * （实测 TCL x32a0：`心跳 heap=30MB/451MB` 远未到上限，进程却在 bundle 就绪后
 * 4~17 秒被杀）。放进 `:node` 进程后，最坏结果只是猫源不可用，首页/普通订阅/播放
 * 都不受影响，主进程还能提示「猫源运行时已退出」并自动重试。</p>
 *
 * <p>协议不变：bootstrap 自己写 `runtime-status.json`（控制端口）与 `work/supervisor.log`，
 * 主进程照旧轮询文件 + 走 127.0.0.1 HTTP，所以隔离对上层是透明的。</p>
 *
 * <p>`node::Start` 一个进程只能调用一次，因此 Node 退出后本服务直接杀掉自己这个进程，
 * 让下一次启动拿到干净的进程；重复的 `onStartCommand` 会被 `started` 挡住。</p>
 */
class NodeHostService : Service() {

    @Volatile
    private var started = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val bootstrap = intent?.getStringExtra(EXTRA_BOOTSTRAP)
        val data = intent?.getStringExtra(EXTRA_DATA)
        val status = intent?.getStringExtra(EXTRA_STATUS)
        if (bootstrap.isNullOrBlank() || data.isNullOrBlank() || status.isNullOrBlank()) {
            Log.w(TAG, "缺少启动参数，忽略")
            stopSelf()
            return START_NOT_STICKY
        }
        if (started) {
            // node::Start 已在本进程跑过：再调一次没有意义，交给主进程重开进程
            Log.i(TAG, "本进程已启动过 Node，忽略重复请求")
            return START_NOT_STICKY
        }
        started = true
        val extraFlags = intent.getStringArrayListExtra(EXTRA_FLAGS).orEmpty()
        val argv = (listOf("node") + extraFlags + listOf(bootstrap, data, status)).toTypedArray()
        val errorFile = File("$status.err")
        runCatching { errorFile.delete() }
        Thread({
            try {
                Log.i(TAG, "启动 libnode：flags=$extraFlags")
                val code = NodeBridge.start(argv)
                Log.i(TAG, "Node 退出 code=$code")
                runCatching { errorFile.writeText("node-exit: code=$code") }
            } catch (t: Throwable) {
                Log.e(TAG, "Node 启动异常", t)
                runCatching { errorFile.writeText("${t.javaClass.name}: ${t.message}") }
            }
            // 进程内的 node 已经结束，必须换一个干净进程才能再起；主进程会重新 startService
            runCatching { Process.killProcess(Process.myPid()) }
        }, "catclaw-nodejs").apply { isDaemon = false }.start()
        // 进程死掉时不希望系统用旧 Intent 复活（会立刻再死一次），由主进程按需重启
        return START_NOT_STICKY
    }

    companion object {
        private const val TAG = "CatClawNodeHost"
        const val EXTRA_BOOTSTRAP = "bootstrap"
        const val EXTRA_DATA = "data"
        const val EXTRA_STATUS = "status"
        const val EXTRA_FLAGS = "flags"

        /** 交给 `:node` 进程执行；调用方随后轮询 status 文件。 */
        fun start(context: Context, bootstrap: File, data: File, status: File, flags: List<String>) {
            val intent = Intent(context, NodeHostService::class.java).apply {
                putExtra(EXTRA_BOOTSTRAP, bootstrap.absolutePath)
                putExtra(EXTRA_DATA, data.absolutePath)
                putExtra(EXTRA_STATUS, status.absolutePath)
                putStringArrayListExtra(EXTRA_FLAGS, ArrayList(flags))
            }
            context.startService(intent)
        }
    }
}
