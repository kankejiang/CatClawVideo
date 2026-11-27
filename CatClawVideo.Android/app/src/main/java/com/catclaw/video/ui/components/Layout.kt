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
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 页面骨架。
 *
 * <p>负责三件容易在每个页面各写一遍、然后写歪的事：</p>
 * <ol>
 *   <li>沉浸式（edge-to-edge）下的安全区：顶栏吃 status bar、底栏吃 navigation bar；</li>
 *   <li>页面底色统一，避免切页时闪一下白；</li>
 *   <li>Snackbar 浮在底栏之上（有底栏时自动上移）。</li>
 * </ol>
 */
@Composable
fun CatClawScreen(
    modifier: Modifier = Modifier,
    topBar: (@Composable () -> Unit)? = null,
    bottomBar: (@Composable () -> Unit)? = null,
    content: @Composable BoxScope.() -> Unit,
) {
    val snackbar = LocalSnackbar.current
    Box(
        modifier = modifier
            .fillMaxSize()
            .background(CatClaw.colors.background),
    ) {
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
 * 标准顶栏：返回 + 标题（可带副标题）+ 右侧动作。
 * 高度固定 56dp，标题单行省略 —— 影视条目名很长，两行会把内容顶下去。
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
                    text = subtitle,
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, content = actions)
    }
}

/** 底部主导航的三个入口。 */
enum class MainTab(val label: String, val icon: ImageVector) {
    Home("首页", Icons.Default.Home),
    Search("搜索", Icons.Default.Search),
    Library("我的", Icons.Default.Person),
}

/**
 * 底部导航。
 *
 * <p>选中态用「品牌色图标 + 低饱和底胶囊 + 品牌色标签」三层表达；未选中只留
 * 次级灰图标。没有做滑动指示器——三个入口是并列关系，不需要暗示顺序。</p>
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
            .background(colors.surface.copy(alpha = 0.98f))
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
            Column(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxSize()
                    .clickable { onSelect(tab) },
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.Center,
            ) {
                Box(
                    modifier = Modifier
                        .width(44.dp)
                        .height(26.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .background(if (active) colors.brandSoft else Color.Transparent),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = tab.icon,
                        contentDescription = tab.label,
                        tint = if (active) colors.brand else colors.textTertiary,
                        modifier = Modifier.size(20.dp),
                    )
                }
                Spacer(Modifier.height(2.dp))
                Text(
                    text = tab.label,
                    style = MaterialTheme.typography.labelSmall,
                    color = if (active) colors.brand else colors.textTertiary,
                )
            }
        }
    }
}

/** 底部弹层的拖拽把手（统一形状，避免每个弹层自己画一条线）。 */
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
