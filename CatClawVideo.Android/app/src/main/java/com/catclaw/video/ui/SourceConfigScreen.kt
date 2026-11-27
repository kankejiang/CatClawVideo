package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTextField
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CountTag
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.InlineNote
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.Panel
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.StatusDot
import com.catclaw.video.ui.components.typeLabel
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.CenteredContent
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.launch

/**
 * 源配置。
 *
 * <p>页面只做两件事：加订阅、选站点。表单区固定在上方（不随列表滚走），
 * 站点列表占据剩余空间 —— 100+ 站点时用户能边滚动边看到当前选中项。</p>
 *
 * <p>站点行直接给出「可用 / 不可用 + 原因」，不可用的站点不再静默消失：
 * 用户能看到它为什么不能用（JS 脚本源、缺少 spider 包），而不是怀疑数据丢了。</p>
 */
@Composable
fun SourceConfigScreen(
    container: AppContainer,
    onBack: () -> Unit,
) {
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val loading by container.loading.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()

    var input by remember { mutableStateOf("") }
    var message by remember { mutableStateOf<String?>(null) }
    var query by remember { mutableStateOf("") }

    val filtered = remember(sites, query) {
        val kw = query.trim()
        if (kw.isEmpty()) sites else sites.filter { it.name.contains(kw, ignoreCase = true) }
    }
    val usableCount = sites.count { it.playable }

    // 回填当前订阅：否则用户面对的是一张空表单，不知道现在加载的是哪一条订阅
    LaunchedEffect(Unit) {
        if (input.isBlank()) {
            container.lastSubscriptionUrl()?.let { input = it }
        }
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "源配置",
                subtitle = if (sites.isEmpty()) "还没有添加订阅" else "$usableCount/${sites.size} 个站点可用",
                onBack = onBack,
            )
        },
    ) {
        Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            LazyColumn(
                modifier = Modifier.widthIn(max = 760.dp).fillMaxSize(),
                contentPadding = PaddingValues(
                    start = Space.screenH,
                    end = Space.screenH,
                    bottom = Space.xxl,
                ),
                verticalArrangement = Arrangement.spacedBy(Space.sm),
            ) {
                    item(key = "form") {
                        Panel(modifier = Modifier.padding(top = Space.sm)) {
                            Text(
                                text = "添加订阅",
                                style = MaterialTheme.typography.titleMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Spacer(Modifier.height(Space.xs))
                            Text(
                                text = "支持 TVBox / 影视仓订阅、单仓 json，也可以直接粘贴 MacCMS 接口地址。",
                                style = MaterialTheme.typography.bodySmall,
                                color = CatClaw.colors.textTertiary,
                            )
                            Spacer(Modifier.height(Space.md))
                            CatClawTextField(
                                value = input,
                                onValueChange = { input = it },
                                placeholder = "https://example.com/tvbox.json",
                                leadingIcon = Icons.Default.Settings,
                                enabled = !loading,
                                helperText = "已保存的订阅会在启动时自动恢复",
                            )
                            Spacer(Modifier.height(Space.md))
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                PrimaryButton(
                                    text = "加载订阅",
                                    onClick = {
                                        val url = input.trim()
                                        if (url.isNotEmpty()) {
                                            message = null
                                            scope.launch {
                                                val result = container.loadSubscription(url)
                                                message = result.fold(
                                                    onSuccess = { list ->
                                                        "已解析 ${list.size} 个站点（可用 ${list.count { it.playable }} 个）"
                                                    },
                                                    onFailure = { it.message ?: "解析失败" },
                                                )
                                            }
                                        }
                                    },
                                    loading = loading,
                                    enabled = input.isNotBlank(),
                                )
                                if (input.isNotEmpty()) {
                                    Spacer(Modifier.width(Space.sm))
                                    GhostButton(text = "清空", onClick = { input = "" })
                                }
                            }
                            message?.let {
                                Spacer(Modifier.height(Space.sm))
                                Text(
                                    text = it,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = CatClaw.colors.success,
                                )
                            }
                            error?.let {
                                Spacer(Modifier.height(Space.sm))
                                InlineNote(text = it, tone = CatClaw.colors.danger)
                            }
                        }
                    }

                    if (sites.isNotEmpty()) {
                        item(key = "sites-header") {
                            Column(modifier = Modifier.padding(top = Space.md)) {
                                SectionHeader(
                                    title = "站点",
                                    subtitle = "点一下切换当前片源",
                                )
                                Spacer(Modifier.height(Space.sm))
                                CatClawTextField(
                                    value = query,
                                    onValueChange = { query = it },
                                    placeholder = "搜索站点名",
                                    leadingIcon = Icons.Default.Search,
                                )
                            }
                        }

                        items(filtered, key = { it.key }) { site ->
                            SiteRow(
                                site = site,
                                selected = site.key == currentSite?.key,
                                onClick = {
                                    if (!site.playable) {
                                        snackbar.show(site.statusNote ?: "该站点当前不可用")
                                    } else if (site.key == currentSite?.key) {
                                        snackbar.show("已经是当前片源")
                                    } else {
                                        scope.launch {
                                            container.selectSite(site)
                                            snackbar.show("已切换到 ${site.name}")
                                        }
                                    }
                                },
                            )
                        }

                        if (filtered.isEmpty()) {
                            item(key = "sites-empty") {
                                EmptyState(
                                    icon = Icons.Default.Settings,
                                    title = "没有匹配的站点",
                                    description = "换个关键词试试",
                                    compact = true,
                                )
                            }
                        }
                    } else {
                        item(key = "empty") {
                            EmptyState(
                                icon = Icons.Default.Settings,
                                title = "还没有站点",
                                description = "在上面的输入框粘贴订阅地址并加载",
                                compact = true,
                            )
                        }
                    }
                }
            }
        }
}

@Composable
private fun SiteRow(site: VodSite, selected: Boolean, onClick: () -> Unit) {
    val colors = CatClaw.colors
    val usable = site.playable
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(colors.surface)
            .border(
                1.dp,
                if (selected) colors.hairlineStrong else colors.hairline,
                CatClawShape.card,
            )
            .clickable(onClick = onClick)
            .padding(horizontal = Space.md, vertical = Space.sm + 2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = site.name,
                    style = MaterialTheme.typography.bodyMedium,
                    color = if (usable) colors.textPrimary else colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (selected) {
                    Spacer(Modifier.width(Space.xs))
                    Icon(
                        Icons.Default.CheckCircle,
                        contentDescription = "当前",
                        tint = colors.brand,
                        modifier = Modifier.size(14.dp),
                    )
                }
            }
            Spacer(Modifier.height(3.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                StatusDot(
                    text = if (usable) typeLabel(site) else (site.statusNote ?: "不可用"),
                    color = if (usable) colors.textTertiary else colors.warning,
                )
            }
        }
        if (usable) {
            CatClawChip(
                text = if (selected) "使用中" else "切换",
                selected = selected,
                onClick = onClick,
            )
        } else {
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(Radius.xs))
                    .background(colors.surfaceElevated)
                    .padding(horizontal = Space.sm, vertical = 3.dp),
            ) {
                Text(
                    text = "不可用",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
    }
}
