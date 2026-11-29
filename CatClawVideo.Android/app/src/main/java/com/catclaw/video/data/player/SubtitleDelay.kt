package com.catclaw.video.data.player

import android.content.Context
import android.os.Looper
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.Renderer
import androidx.media3.exoplayer.text.TextOutput
import androidx.media3.exoplayer.text.TextRenderer
import com.catclaw.video.data.prefs.Prefs
import java.lang.reflect.InvocationHandler
import java.lang.reflect.InvocationTargetException
import java.lang.reflect.Method
import java.lang.reflect.Proxy

/**
 * 字幕时间轴偏移（移植 TVBox `SUBTITLE_TIME_DELAY` 与
 * `SubtitleOffsetRenderersFactory`）。
 *
 * <p>正值 = 字幕延后显示，负值 = 字幕提前。偏移在 TextRenderer 渲染时
 * 从播放位置里扣减，因此内置字幕与外挂字幕同时生效，修改后无需重建播放器。</p>
 */
object SubtitleDelay {

    private const val MAX_MS = 30_000

    @Volatile
    private var delayMs: Int = 0

    fun currentMs(): Int = delayMs

    fun setMs(value: Int) {
        delayMs = value.coerceIn(-MAX_MS, MAX_MS)
    }

    /** 建播放器时从设置同步一次。 */
    fun load(context: Context) {
        delayMs = Prefs.subtitleDelayMs(context)
    }

    /**
     * 包装 [DefaultRenderersFactory] 生成的字幕渲染器：
     * 在 `render(positionUs)` 时把位置前后移动 [delayMs]，实现时间轴偏移。
     */
    class RenderersFactory(
        context: Context,
        private val provider: () -> Int = { currentMs() },
    ) : DefaultRenderersFactory(context) {

        override fun buildTextRenderers(
            context: Context,
            output: TextOutput,
            outputLooper: Looper,
            extensionRendererMode: Int,
            out: ArrayList<Renderer>,
        ) {
            val first = out.size
            super.buildTextRenderers(context, output, outputLooper, extensionRendererMode, out)
            for (i in first until out.size) {
                val original = out[i]
                // Media3 1.10 默认只收 application/x-media3-cues 已解码样本，
                // 外挂 srt/ass/vtt 与 CEA-608 都要走旧版解码，否则直接报错。
                if (original is TextRenderer) {
                    original.experimentalSetLegacyDecodingEnabled(true)
                }
                out[i] = Proxy.newProxyInstance(
                    Renderer::class.java.classLoader,
                    arrayOf(Renderer::class.java),
                    OffsetHandler(original, provider),
                ) as Renderer
            }
        }
    }

    private class OffsetHandler(
        private val original: Renderer,
        private val provider: () -> Int,
    ) : InvocationHandler {

        override fun invoke(proxy: Any, method: Method, args: Array<out Any>?): Any? {
            try {
                if (method.name == "render" && args != null && args.isNotEmpty() &&
                    args[0] is Long
                ) {
                    val shifted = Array<Any?>(args.size) { args[it] }
                    shifted[0] = maxOf(0L, (args[0] as Long) - provider() * 1000L)
                    return method.invoke(original, *shifted)
                }
                return if (args == null) method.invoke(original) else method.invoke(original, *args)
            } catch (e: InvocationTargetException) {
                throw e.cause ?: e
            }
        }
    }
}
