package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Autorenew
import androidx.compose.material.icons.filled.Smartphone
import androidx.compose.material.icons.filled.Tv
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.device.DeviceProfile
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space

/**
 * 首次启动的「显示方式」引导页。
 *
 * <p>为什么要有这一页：设备形态直接决定全屏播放怎么转屏 —— 手机横竖都能转，
 * 短剧（9:16）横屏播反而难受；电视/盒子物理上不可能竖起来，任何视频都必须横屏。
 * 这个选择**第一次启动就必须做**（做完才进主界面），之后可以在
 * 「设置 → 设备设置」里改。</p>
 *
 * <p>默认选中「自动」，并把自动识别的结果直接显示在底部，用户不用理解参数。</p>
 */
@Composable
fun DisplaySetupScreen(onDone: () -> Unit) {
    val context = LocalContext.current
    val colors = CatClaw.colors
    var mode by remember { mutableIntStateOf(DeviceProfile.MODE_AUTO) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(
                Brush.verticalGradient(
                    listOf(colors.background, colors.surfaceSunken),
                )
            )
            .statusBarsPadding()
            .navigationBarsPadding()
            .padding(horizontal = Space.xl, vertical = Space.lg),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Spacer(Modifier.weight(0.7f))

        Text(
            text = "猫爪影视",
            style = MaterialTheme.typography.displaySmall.copy(fontWeight = FontWeight.ExtraBold),
            color = colors.brand,
        )
        Spacer(Modifier.height(Space.sm))
        Text(
            text = "先选一下显示方式",
            style = MaterialTheme.typography.headlineSmall.copy(fontWeight = FontWeight.Bold),
            color = colors.textPrimary,
        )
        Spacer(Modifier.height(Space.xs))
        Text(
            text = "决定全屏播放时屏幕怎么转。之后可以在「设置 → 设备设置」里修改。",
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(Space.xl))

        ModeCard(
            selected = mode == DeviceProfile.MODE_AUTO,
            icon = Icons.Default.Autorenew,
            title = "自动识别（推荐）",
            desc = "按分辨率与触屏自动判断；手机按视频横竖转屏，电视恒横屏",
            onClick = { mode = DeviceProfile.MODE_AUTO },
        )
        Spacer(Modifier.height(Space.sm))
        ModeCard(
            selected = mode == DeviceProfile.MODE_PHONE,
            icon = Icons.Default.Smartphone,
            title = "手机",
            desc = "横屏电影全屏时转横屏，竖屏短剧保持竖屏",
            onClick = { mode = DeviceProfile.MODE_PHONE },
        )
        Spacer(Modifier.height(Space.sm))
        ModeCard(
            selected = mode == DeviceProfile.MODE_TV,
            icon = Icons.Default.Tv,
            title = "电视 / 盒子",
            desc = "无论视频是横是竖，全屏一律横屏显示",
            onClick = { mode = DeviceProfile.MODE_TV },
        )

        Spacer(Modifier.weight(1f))

        PrimaryButton(
            text = "开始使用",
            onClick = {
                Prefs.setDeviceMode(context, mode)
                Prefs.setDisplayOnboarded(context, true)
                onDone()
            },
            modifier = Modifier.fillMaxWidth(),
        )
        Spacer(Modifier.height(Space.sm))
        Text(
            text = DeviceProfile.autoSummary(context),
            style = MaterialTheme.typography.labelSmall,
            color = colors.textTertiary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(Space.xs))
    }
}

@Composable
private fun ModeCard(
    selected: Boolean,
    icon: ImageVector,
    title: String,
    desc: String,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(Radius.md)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(shape)
            .background(if (selected) colors.brandSoft else colors.surface)
            .border(1.dp, if (selected) colors.brand else colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = Space.md, vertical = Space.md),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Start,
    ) {
        Box(
            modifier = Modifier
                .size(38.dp)
                .clip(CircleShape)
                .background(colors.brand.copy(alpha = if (selected) 0.22f else 0.10f)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = icon,
                contentDescription = null,
                tint = if (selected) colors.brand else colors.textSecondary,
                modifier = Modifier.size(20.dp),
            )
        }
        Spacer(Modifier.width(Space.md))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = desc,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textSecondary,
            )
        }
        Spacer(Modifier.width(Space.sm))
        Box(
            modifier = Modifier
                .size(20.dp)
                .clip(CircleShape)
                .border(2.dp, if (selected) colors.brand else colors.hairlineStrong, CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            if (selected) {
                Box(
                    modifier = Modifier
                        .size(10.dp)
                        .clip(CircleShape)
                        .background(colors.brand),
                )
            }
        }
    }
}
