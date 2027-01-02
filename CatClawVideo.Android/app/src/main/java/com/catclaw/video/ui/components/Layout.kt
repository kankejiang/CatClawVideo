package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.calculateStartPadding
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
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
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.BuildConfig
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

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
        // 横屏时导航栏通常在右侧；只补 End 安全区。部分电视固件会把左侧 cutout/overscan
        // 报成很大的安全区，两边都补会在侧栏和内容之间留下明显空白。
        Column(
            modifier = Modifier
                .fillMaxSize()
                .windowInsetsPadding(
                    WindowInsets.safeDrawing.only(WindowInsetsSides.End)
                ),
        ) {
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
            IconButton(
                onClick = onBack,
                modifier = Modifier.focusRing(
                    RoundedCornerShape(Radius.pill),
                    scaleOnFocus = false,
                ),
            ) {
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
    libraryBadge: Int = 0,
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
                    Box {
                        Icon(
                            imageVector = tab.icon,
                            contentDescription = tab.label,
                            tint = if (active) colors.brand else colors.textTertiary,
                            modifier = Modifier.size(21.dp),
                        )
                        if (tab == MainTab.Library && libraryBadge > 0) {
                            UpdateCountBadge(
                                count = libraryBadge,
                                compact = true,
                                modifier = Modifier
                                    .align(Alignment.TopEnd)
                                    .offset(x = 9.dp, y = (-5).dp),
                            )
                        }
                    }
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
 * 横屏左侧导航栏（灯箱栏）：样式对齐 Windows 端 Rail。
 *
 * <p>88dp 宽、下沉底色 + 右侧 1dp 发丝边；导航项 64×58、圆角 8dp，图标在上文字在下
 * （图标 20dp、文字 11sp），选中项品牌软底 + 品牌色图标/文字并加粗；底部固定「设置」
 * 与版本号。矮屏手机横屏时自动压缩项高与间距，避免底部设置/版本被挤出屏幕。</p>
 */
@Composable
fun CatClawSideRail(
    selected: MainTab,
    onSelect: (MainTab) -> Unit,
    onSettings: () -> Unit,
    modifier: Modifier = Modifier,
    libraryBadge: Int = 0,
) {
    val colors = CatClaw.colors
    // 横屏时挖孔/刘海通常落在左侧边缘：背景延伸到挖孔区，导航内容整体右移进 88dp 安全区，
    // 否则在带挖孔的手机上 88dp 会被吃掉近一半（实测 128px/49dp），项宽被压扁、版本号被截断。
    // 个别电视固件会把左侧 overscan 报成巨大的 displayCutout，88dp 侧栏会被撑到
    // 一百多 dp，首页/设置左侧出现大片空白。这里最多避让 24dp。
    val cutoutStart = WindowInsets.displayCutout.asPaddingValues()
        .calculateStartPadding(LocalLayoutDirection.current)
        .coerceAtMost(24.dp)
    BoxWithConstraints(
        modifier = modifier
            .width(Sizes.rail + cutoutStart)
            .fillMaxHeight()
            .background(colors.surfaceSunken)
            .drawBehind {
                drawLine(
                    color = colors.hairline,
                    start = Offset(size.width, 0f),
                    end = Offset(size.width, size.height),
                    strokeWidth = 1.dp.toPx(),
                )
            },
    ) {
        // 横屏手机高度通常只有 360~400dp，沿用 PC 的 58dp 项高会顶掉底部设置/版本。
        val compact = maxHeight < 430.dp
        val showVersion = !compact || maxHeight >= 350.dp
        val itemSpacing = if (compact) 4.dp else Space.sm
        val bottomSpacing = if (compact) Space.sm else 14.dp
        Column(
            modifier = Modifier
                .align(Alignment.CenterEnd)
                .width(Sizes.rail)
                .fillMaxHeight()
                // 只避让系统栏；不用 safeDrawing，避免横屏搜片弹输入法时整条导航被顶上去
                .windowInsetsPadding(WindowInsets.systemBars.only(WindowInsetsSides.Vertical))
                .padding(
                    top = if (compact) 10.dp else 18.dp,
                    bottom = if (compact) 10.dp else 16.dp,
                ),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(itemSpacing),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                MainTab.entries.forEach { tab ->
                    RailNavItem(
                        label = tab.label,
                        icon = tab.icon,
                        active = tab == selected,
                        compact = compact,
                        badge = if (tab == MainTab.Library) libraryBadge else 0,
                        onClick = { onSelect(tab) },
                    )
                }
            }
            Spacer(Modifier.weight(1f))
            Column(
                verticalArrangement = Arrangement.spacedBy(bottomSpacing),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                RailNavItem(
                    label = "设置",
                    icon = Icons.Default.Settings,
                    active = false,
                    compact = compact,
                    onClick = onSettings,
                )
                // 极矮的横屏（分屏/小屏）优先保证按钮可点，版本号让位。
                if (showVersion) {
                    Text(
                        text = "V ${BuildConfig.VERSION_NAME.substringBefore('-')}",
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontSize = 9.sp,
                            lineHeight = 12.sp,
                            letterSpacing = 0.8.sp,
                            fontWeight = FontWeight.Normal,
                        ),
                        color = colors.textTertiary,
                        maxLines = 1,
                    )
                }
            }
        }
    }
}

/** 侧栏单个导航项：图标在上、文字在下；选中态软底 + 品牌色 + SemiBold（对齐 PC RailButtonStyle）。 */
@Composable
private fun RailNavItem(
    label: String,
    icon: ImageVector,
    active: Boolean,
    compact: Boolean,
    onClick: () -> Unit,
    badge: Int = 0,
) {
    val colors = CatClaw.colors
    val tint = if (active) colors.brand else colors.textSecondary
    val shape = RoundedCornerShape(Space.sm)
    Column(
        modifier = Modifier
            .size(width = 64.dp, height = if (compact) 48.dp else 58.dp)
            .clip(shape)
            .background(if (active) colors.brandSoft else Color.Transparent)
            .focusRing(shape, scaleOnFocus = false)
            .clickable { onClick() },
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Box {
            Icon(
                imageVector = icon,
                contentDescription = label,
                tint = tint,
                modifier = Modifier.size(if (compact) 19.dp else 20.dp),
            )
            if (badge > 0) {
                UpdateCountBadge(
                    count = badge,
                    compact = true,
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .offset(x = 9.dp, y = (-5).dp),
                )
            }
        }
        Spacer(Modifier.height(if (compact) 2.dp else Space.xs))
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall.copy(
                fontSize = if (compact) 10.sp else 11.sp,
                lineHeight = if (compact) 13.sp else 14.sp,
                letterSpacing = 0.6.sp,
                fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
            ),
            color = tint,
            maxLines = 1,
        )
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
