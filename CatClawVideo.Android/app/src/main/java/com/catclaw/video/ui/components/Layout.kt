package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Pets
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.delay
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 页面骨架。
 *
 * <p>负责三件事：沉浸式安全区、统一底色、Snackbar 浮在底栏之上。</p>
 */
@Composable
fun CatClawScreen(
    modifier: Modifier = Modifier,
    topBar: (@Composable () -> Unit)? = null,
    bottomBar: (@Composable () -> Unit)? = null,
    /** 背景层（壁纸等），画在内容下面。 */
    background: (@Composable () -> Unit)? = null,
    content: @Composable BoxScope.() -> Unit,
) {
    val snackbar = LocalSnackbar.current
    Box(
        modifier = modifier
            .fillMaxSize()
            .background(CatClaw.colors.background),
    ) {
        if (background != null) {
            Box(modifier = Modifier.fillMaxSize()) { background() }
        }
        Column(modifier = Modifier.fillMaxSize()) {
            if (topBar != null) {
                Box(modifier = Modifier.statusBarsPadding()) { topBar() }
            }
            Box(modifier = Modifier.weight(1f).fillMaxWidth()) { content() }
            if (bottomBar != null) {
                Box(modifier = Modifier.navigationBarsPadding()) { bottomBar() }
            }
        }
        CatClawSnackbarHost(
            state = snackbar,
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .navigationBarsPadding()
                .padding(bottom = if (bottomBar != null) Sizes.bottomBar + Space.md else Space.lg)
                .padding(horizontal = Space.lg),
        )
    }
}

/**
 * 标准顶栏：返回 + 标题（可带小写英文副标题）+ 右侧动作。
 */
@Composable
fun CatClawTopBar(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    onBack: (() -> Unit)? = null,
    actions: @Composable RowScope.() -> Unit = {},
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .height(Sizes.topBar)
            .padding(horizontal = if (onBack != null) Space.xs else Space.screenH),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (onBack != null) {
            IconButton(onClick = onBack) {
                Icon(
                    Icons.AutoMirrored.Filled.ArrowBack,
                    contentDescription = "返回",
                    tint = CatClaw.colors.textPrimary,
                )
            }
        }
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleLarge,
                color = CatClaw.colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (!subtitle.isNullOrBlank()) {
                Text(
                    text = subtitle.uppercase(),
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        letterSpacing = 1.2.sp,
                    ),
                    color = CatClaw.colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, content = actions)
    }
}

/** 主导航的四个入口。 */
enum class MainTab(val label: String, val icon: ImageVector) {
    Home("首页", Icons.Default.Home),
    Live("直播", Icons.Default.LiveTv),
    Search("搜索", Icons.Default.Search),
    Library("我的", Icons.Default.Person),
}

/**
 * 竖屏底部导航：四个入口，选中项橙色图标 + 顶部 2dp 指示条。
 */
@Composable
fun CatClawBottomBar(
    selected: MainTab,
    onSelect: (MainTab) -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Row(
        modifier = modifier
            .fillMaxWidth()
            .height(Sizes.bottomBar)
            .background(colors.surfaceSunken.copy(alpha = 0.98f))
            .drawBehind {
                drawLine(
                    color = colors.hairline,
                    start = Offset(0f, 0f),
                    end = Offset(size.width, 0f),
                    strokeWidth = 1.dp.toPx(),
                )
            },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        MainTab.entries.forEach { tab ->
            val active = tab == selected
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxHeight()
                    .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
                    .clickable { onSelect(tab) },
            ) {
                if (active) {
                    Box(
                        modifier = Modifier
                            .align(Alignment.TopCenter)
                            .width(20.dp)
                            .height(2.dp)
                            .clip(RoundedCornerShape(bottomStart = 2.dp, bottomEnd = 2.dp))
                            .background(colors.brand),
                    )
                }
                Column(
                    modifier = Modifier.align(Alignment.Center),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Icon(
                        imageVector = tab.icon,
                        contentDescription = tab.label,
                        tint = if (active) colors.brand else colors.textTertiary,
                        modifier = Modifier.size(21.dp),
                    )
                    Spacer(Modifier.height(3.dp))
                    Text(
                        text = tab.label,
                        style = MaterialTheme.typography.labelSmall,
                        color = if (active) colors.brand else colors.textTertiary,
                    )
                }
            }
        }
    }
}

/**
 * 横屏顶栏（TVBox 原版式）：品牌 + 四个导航项 + 时钟 + 设置。
 */
@Composable
fun CatClawTopNav(
    selected: MainTab,
    onSelect: (MainTab) -> Unit,
    onSettings: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    var clock by remember { mutableStateOf("") }
    LaunchedEffect(Unit) {
        val fmt = SimpleDateFormat("HH:mm", Locale.getDefault())
        while (true) {
            clock = fmt.format(Date())
            delay(20_000)
        }
    }

    Row(
        modifier = modifier
            .fillMaxWidth()
            .height(Sizes.topBar)
            .background(colors.surface.copy(alpha = 0.92f))
            .drawBehind {
                drawLine(
                    color = colors.hairline,
                    start = Offset(0f, size.height),
                    end = Offset(size.width, size.height),
                    strokeWidth = 1.dp.toPx(),
                )
            }
            .padding(horizontal = Space.lg),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        // 品牌
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(
                modifier = Modifier
                    .size(30.dp)
                    .clip(RoundedCornerShape(9.dp))
                    .background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand))),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    Icons.Default.Pets,
                    contentDescription = null,
                    tint = colors.onBrand,
                    modifier = Modifier.size(18.dp),
                )
            }
            Spacer(Modifier.width(Space.sm))
            Text(
                text = "猫爪影视",
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
                color = colors.textPrimary,
            )
            Spacer(Modifier.width(6.dp))
            Text(
                text = "CATCLAW",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 2.sp,
                ),
                color = colors.textTertiary,
                modifier = Modifier.padding(bottom = 2.dp),
            )
        }

        Spacer(Modifier.width(Space.xl))

        MainTab.entries.forEach { tab ->
            val active = tab == selected
            Box(
                modifier = Modifier
                    .fillMaxHeight()
                    .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
                    .clickable { onSelect(tab) },
            ) {
                Row(
                    modifier = Modifier
                        .fillMaxHeight()
                        .padding(horizontal = Space.lg),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    Icon(
                        imageVector = tab.icon,
                        contentDescription = null,
                        tint = if (active) colors.brand else colors.textSecondary,
                        modifier = Modifier.size(18.dp),
                    )
                    Text(
                        text = tab.label,
                        style = MaterialTheme.typography.labelLarge.copy(
                            fontWeight = if (active) FontWeight.Bold else FontWeight.Medium,
                        ),
                        color = if (active) colors.textPrimary else colors.textSecondary,
                    )
                }
                if (active) {
                    Box(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth(0.62f)
                            .height(2.dp)
                            .background(Brush.horizontalGradient(listOf(colors.brand, colors.brandSecondary))),
                    )
                }
            }
        }

        Spacer(Modifier.weight(1f))

        Text(
            text = clock,
            style = MaterialTheme.typography.labelMedium.copy(fontFamily = FontFamily.Monospace),
            color = colors.textSecondary,
            modifier = Modifier.padding(end = Space.sm),
        )
        IconButton(
            onClick = onSettings,
            modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
        ) {
            Icon(Icons.Default.Settings, contentDescription = "设置", tint = colors.textSecondary)
        }
    }
}

/** 底部弹层的拖拽把手。 */
@Composable
fun CatClawSheetHandle(modifier: Modifier = Modifier) {
    Box(
        modifier = modifier
            .fillMaxWidth()
            .padding(top = Space.sm, bottom = Space.xs),
        contentAlignment = Alignment.Center,
    ) {
        Box(
            modifier = Modifier
                .width(36.dp)
                .height(4.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(CatClaw.colors.textTertiary.copy(alpha = 0.55f)),
        )
    }
}

/** 用量极少的透明占位色（供组件默认参数使用）。 */
internal val TransparentColor = Color.Transparent
