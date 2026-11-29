package com.catclaw.video.ui

import androidx.compose.foundation.Canvas
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.danmaku.DanmakuSource
import kotlin.math.min

/**
 * 弹幕层。
 *
 * <p>原实现按 5 秒一次的位置上报绘制，弹幕是「跳格」的。现在改成两条时钟：</p>
 * <ol>
 *   <li>播放器每 500ms 上报的位置作为**校准锚点**，差值超过 800ms（拖拽/切集）才对齐；</li>
 *   <li>播放中按帧推进本地时钟（[androidx.compose.runtime.withFrameMillis]），
 *       暂停时循环退出、时间冻结。</li>
 * </ol>
 *
 * <p>性能：文字宽度用 [android.graphics.Paint.measureText] 而不是 Compose 的
 * TextMeasurer（后者每帧为每条弹幕生成一个 TextLayout），并复用同一个 Paint。
 * 状态读取放在 DrawScope 内，只触发重绘、不触发重组。</p>
 */
@Composable
fun DanmakuLayer(
    positionMs: Long,
    cues: List<DanmakuSource.Cue>,
    enabled: Boolean,
    playing: Boolean,
    modifier: Modifier = Modifier,
    maxOnScreen: Int = 40,
    fontScale: Float = 1f,
    opacity: Float = 1f,
    durationSec: Float = 8f,
    showScroll: Boolean = true,
    showTop: Boolean = true,
    showBottom: Boolean = true,
) {
    if (!enabled || cues.isEmpty()) return

    var nowMs by remember { mutableLongStateOf(positionMs) }

    // 校准：只有明显跳变才对齐，避免每 500ms 的上报把平滑时钟拽回去
    LaunchedEffect(positionMs) {
        if (kotlin.math.abs(positionMs - nowMs) > 800) nowMs = positionMs
    }

    // 播放中按帧推进；暂停时协程结束，时间自然停住
    LaunchedEffect(playing) {
        if (!playing) return@LaunchedEffect
        var lastFrame = 0L
        while (true) {
            androidx.compose.runtime.withFrameMillis { frameTime ->
                if (lastFrame != 0L) nowMs += (frameTime - lastFrame)
                lastFrame = frameTime
            }
        }
    }

    val paint = remember {
        android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply {
            setShadowLayer(2.5f, 1f, 1f, android.graphics.Color.BLACK)
        }
    }

    Canvas(modifier = modifier) {
        val nowSec = nowMs / 1000f
        val windowStart = nowSec - durationSec

        // 二分定位时间窗右端，避免每帧线性扫描几千条弹幕
        var lo = 0
        var hi = cues.size
        while (lo < hi) {
            val mid = (lo + hi) ushr 1
            if (cues[mid].timeSec <= nowSec) lo = mid + 1 else hi = mid
        }
        var start = lo - 1
        while (start >= 0 && cues[start].timeSec >= windowStart) start--
        val from = (start + 1).coerceAtLeast(0)
        if (lo <= from) return@Canvas

        val basePx = 14.sp.toPx() * fontScale
        val lineHeight = basePx * 1.85f
        val lanes = min(9, (size.height / lineHeight).toInt().coerceAtLeast(1))
        val end = min(lo, from + maxOnScreen)

        for (i in from until end) {
            val cue = cues[i]
            val elapsed = nowSec - cue.timeSec
            if (elapsed < 0f || elapsed > durationSec) continue

            val alpha = when {
                elapsed < 0.2f -> elapsed / 0.2f
                elapsed > durationSec - 0.6f -> ((durationSec - elapsed) / 0.6f).coerceIn(0f, 1f)
                else -> 1f
            } * opacity
            if (alpha <= 0.02f) continue

            val modeEnabled = when (cue.mode) {
                4 -> showBottom
                5 -> showTop
                else -> showScroll
            }
            if (!modeEnabled) continue

            paint.textSize = basePx * when {
                cue.fontSize >= 36 -> 1.45f
                cue.fontSize >= 25 -> 1.2f
                else -> 1f
            }
            paint.color = android.graphics.Color.argb(
                (alpha * 255).toInt(),
                (cue.color shr 16) and 0xFF,
                (cue.color shr 8) and 0xFF,
                cue.color and 0xFF,
            )
            val textWidth = paint.measureText(cue.text)

            val x: Float
            val y: Float
            when (cue.mode) {
                4 -> { // 底部固定
                    x = (size.width - textWidth) / 2f
                    y = size.height - lineHeight
                }
                5 -> { // 顶部固定
                    x = (size.width - textWidth) / 2f
                    y = lineHeight * 1.1f
                }
                else -> { // 滚动：durationSec 内从左滑到右
                    val progress = (elapsed / durationSec).coerceIn(0f, 1f)
                    x = size.width - (size.width + textWidth) * progress
                    val lane = (cue.text.hashCode() and Int.MAX_VALUE) % lanes
                    y = lineHeight * (lane + 1)
                }
            }

            drawIntoCanvas { canvas ->
                canvas.nativeCanvas.drawText(cue.text, x, y, paint)
            }
        }
    }
}
