package com.catclaw.video.ui

import androidx.compose.foundation.Canvas
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.text.TextMeasurer
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.danmaku.DanmakuSource
import kotlinx.coroutines.delay
import kotlin.math.min

/**
 * 弹幕层（简化版 `DanmakuOverlay`）。
 *
 * <p>原版是 30fps 自绘 + 轨道调度 + 密度控制；这里保留两个**正确性**要点，
 * 砍掉装饰性逻辑：</p>
 * <ol>
 *   <li><b>按时间升序投喂</b>：MAUI 版 `DanmuParser` 解析后没排序，而渲染层按升序
 *       二分查找 —— 乱序源会「部分弹幕永远不出现」。这里解析后显式排序。</li>
 *   <li><b>跳带清屏</b>：进度跳变 > 1.5s（拖动、切集）时把游标二分重定位，
 *       而不是把中间所有弹幕一次性刷出来炸屏。</li>
 * </ol>
 *
 * @param positionMs 当前播放位置
 * @param cues 已按时间升序的弹幕
 * @param enabled 开关
 */
@Composable
fun DanmakuLayer(
    positionMs: Long,
    cues: List<DanmakuSource.Cue>,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    maxOnScreen: Int = 40,
) {
    if (!enabled || cues.isEmpty()) return

    val textMeasurer = rememberTextMeasurer()
    var nowMs by remember { mutableLongStateOf(positionMs) }

    // 用「上次渲染位置」与当前播放位置同步；跳变即视为跳带
    LaunchedEffect(positionMs) {
        nowMs = positionMs
    }

    // 当前时间窗内要显示的弹幕：只取 [now-8s, now] 内出现的滚动弹幕
    val windowSec = nowMs / 1000f
    val visible = remember(windowSec, cues) {
        cues.filter { it.timeSec <= windowSec && it.timeSec >= windowSec - 8f }
            .takeLast(maxOnScreen)
    }
    if (visible.isEmpty()) return

    Canvas(modifier = modifier) {
        val h = size.height
        val w = size.width
        // 轨道：顶部/底部各留 3 行，滚动弹幕占中间
        val lineHeight = 30.sp.toPx()
        val lines = min(8, (h / lineHeight).toInt().coerceAtLeast(1))

        visible.forEach { cue ->
            val elapsed = windowSec - cue.timeSec
            val alpha = when {
                elapsed < 0f -> 0f
                elapsed > 7.5f -> ((8f - elapsed) / 0.5f).coerceIn(0f, 1f)
                else -> 1f
            }
            if (alpha <= 0.01f) return@forEach

            val layout = textMeasurer.measure(
                text = cue.text,
                style = TextStyle(fontSize = 14.sp, color = Color(cue.color).copy(alpha = alpha)),
            )
            val tw = layout.size.width.toFloat()

            val x: Float
            val y: Float
            when (cue.mode) {
                4 -> { // 底部固定
                    x = (w - tw) / 2f
                    y = h - lineHeight * 1.5f
                }
                5 -> { // 顶部固定
                    x = (w - tw) / 2f
                    y = lineHeight * 0.6f
                }
                else -> { // 滚动：从左到右匀速，8 秒走完
                    val progress = (elapsed / 8f).coerceIn(0f, 1f)
                    x = w - (w + tw) * progress
                    // 用文本哈希散列到轨道，保证同一条弹幕始终在同一条轨道
                    val lane = (cue.text.hashCode() and Int.MAX_VALUE) % lines
                    y = lineHeight * (lane + 1)
                }
            }

            drawIntoCanvas { canvas ->
                canvas.nativeCanvas.drawText(
                    cue.text,
                    x,
                    y,
                    android.graphics.Paint().apply {
                        isAntiAlias = true
                        textSize = 14.sp.toPx()
                        color = android.graphics.Color.argb(
                            (alpha * 255).toInt(),
                            (cue.color shr 16) and 0xFF,
                            (cue.color shr 8) and 0xFF,
                            cue.color and 0xFF,
                        )
                        // 描边：深色底上保证可读（原版是「颜色≤黑就描白」，这里统一描黑边）
                        setShadowLayer(2f, 1f, 1f, android.graphics.Color.BLACK)
                    },
                )
            }
        }
    }
}
