package com.catclaw.video.ui.components

import android.content.Context
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.theme.CatClaw
import kotlin.math.roundToInt

/**
 * 弹幕样式设置（播放页与设置页共用）。
 *
 * <p>移植 TVBox 的弹幕设置项：字号、透明度、速度、显示区域。
 * 每次改动立即写盘并回调 [onChange]，播放页可以实时预览。</p>
 */
@Composable
fun DanmakuSettingsDialog(
    context: Context,
    onDismiss: () -> Unit,
    onChange: () -> Unit = {},
) {
    val colors = CatClaw.colors
    var fontScale by remember { mutableFloatStateOf(Prefs.danmakuFontScale(context)) }
    var opacity by remember { mutableFloatStateOf(Prefs.danmakuOpacity(context)) }
    var duration by remember { mutableFloatStateOf(Prefs.danmakuDuration(context)) }
    var showScroll by remember { mutableStateOf(Prefs.danmakuShowScroll(context)) }
    var showTop by remember { mutableStateOf(Prefs.danmakuShowTop(context)) }
    var showBottom by remember { mutableStateOf(Prefs.danmakuShowBottom(context)) }
    // 屏蔽词：每行一条，/正则/ 写法可用；改动即写盘，播放页按它实时重算弹幕
    var blockWords by remember { mutableStateOf(Prefs.danmakuBlockWords(context).joinToString("\n")) }

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = colors.surface,
        title = { Text("弹幕设置", color = colors.textPrimary) },
        text = {
            Column(modifier = Modifier.verticalScroll(rememberScrollState())) {
                SliderRow(
                    label = "字号",
                    valueText = "${(fontScale * 100).roundToInt()}%",
                    value = fontScale,
                    range = 0.7f..1.6f,
                    onChange = {
                        fontScale = it
                        Prefs.setDanmakuFontScale(context, it)
                        onChange()
                    },
                )
                SliderRow(
                    label = "不透明度",
                    valueText = "${(opacity * 100).roundToInt()}%",
                    value = opacity,
                    range = 0.2f..1f,
                    onChange = {
                        opacity = it
                        Prefs.setDanmakuOpacity(context, it)
                        onChange()
                    },
                )
                SliderRow(
                    label = "滚动时长",
                    valueText = "${duration.roundToInt()} 秒",
                    value = duration,
                    range = 4f..12f,
                    onChange = {
                        duration = it
                        Prefs.setDanmakuDuration(context, it)
                        onChange()
                    },
                )
                SettingsSwitchRow(
                    label = "滚动弹幕",
                    checked = showScroll,
                    onChange = {
                        showScroll = it
                        Prefs.setDanmakuShowScroll(context, it)
                        onChange()
                    },
                )
                SettingsSwitchRow(
                    label = "顶部弹幕",
                    checked = showTop,
                    onChange = {
                        showTop = it
                        Prefs.setDanmakuShowTop(context, it)
                        onChange()
                    },
                )
                SettingsSwitchRow(
                    label = "底部弹幕",
                    checked = showBottom,
                    onChange = {
                        showBottom = it
                        Prefs.setDanmakuShowBottom(context, it)
                        onChange()
                    },
                )
                Spacer(Modifier.height(8.dp))
                CatClawTextField(
                    value = blockWords,
                    onValueChange = {
                        blockWords = it
                        Prefs.setDanmakuBlockWords(context, it.split('\n'))
                        onChange()
                    },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 64.dp, max = 104.dp),
                    label = "屏蔽词（每行一个，/正则/ 可用）",
                    placeholder = "例：剧透党 或 /^[0-9]+$/",
                    singleLine = false,
                )
                Spacer(Modifier.height(4.dp))
                TextButton(onClick = {
                    fontScale = 1f
                    opacity = 1f
                    duration = 8f
                    showScroll = true
                    showTop = true
                    showBottom = true
                    Prefs.setDanmakuFontScale(context, 1f)
                    Prefs.setDanmakuOpacity(context, 1f)
                    Prefs.setDanmakuDuration(context, 8f)
                    Prefs.setDanmakuShowScroll(context, true)
                    Prefs.setDanmakuShowTop(context, true)
                    Prefs.setDanmakuShowBottom(context, true)
                    onChange()
                }) {
                    Text("恢复默认", color = colors.textSecondary)
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("完成", color = colors.brand)
            }
        },
    )
}

@Composable
private fun SliderRow(
    label: String,
    valueText: String,
    value: Float,
    range: ClosedFloatingPointRange<Float>,
    onChange: (Float) -> Unit,
) {
    val colors = CatClaw.colors
    Column(modifier = Modifier.fillMaxWidth()) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = label,
                style = MaterialTheme.typography.bodySmall,
                color = colors.textSecondary,
                modifier = Modifier.weight(1f),
            )
            Text(
                text = valueText,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
            )
        }
        Slider(
            value = value,
            onValueChange = onChange,
            valueRange = range,
            colors = SliderDefaults.colors(
                thumbColor = colors.brand,
                activeTrackColor = colors.brand,
                inactiveTrackColor = Color.White.copy(alpha = 0.16f),
            ),
        )
    }
}

@Composable
private fun SettingsSwitchRow(
    label: String,
    checked: Boolean,
    onChange: (Boolean) -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier.fillMaxWidth().height(40.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
            modifier = Modifier.weight(1f),
        )
        Spacer(Modifier.width(8.dp))
        Switch(
            checked = checked,
            onCheckedChange = onChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = Color.White,
                checkedTrackColor = colors.brand,
                uncheckedThumbColor = Color.White,
                uncheckedTrackColor = colors.surfaceElevated,
            ),
        )
    }
}
