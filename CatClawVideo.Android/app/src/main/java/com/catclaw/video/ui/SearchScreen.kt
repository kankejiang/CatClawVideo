package com.catclaw.video.ui

import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.InlineNote
import com.catclaw.video.ui.components.PosterCard
import com.catclaw.video.ui.components.PosterGridSkeleton
import com.catclaw.video.ui.components.SearchField
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.posterColumns
import com.catclaw.video.ui.theme.rememberWidthClass
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 搜索页。
 *
 * <p>交互要点：</p>
 * <ul>
 *   <li>进入即聚焦输入框；回车即搜，不需要再点按钮；</li>
 *   <li><b>渐进式结果</b>：每个站点返回就追加，搜索进行中也能点开已出现的结果；</li>
 *   <li>结果卡标注来源站点（同名片在多源下必须能区分）；</li>
 *   <li>搜索范围（可用站点数）在顶栏副标题里先讲清楚，避免「搜不到」被误解成没资源。</li>
 * </ul>
 */
@Composable
fun SearchScreen(
    container: AppContainer,
    bottomBar: @Composable () -> Unit,
    onOpenItem: (VodItem) -> Unit,
) {
    val sites by container.sites.collectAsStateWithLifecycle()
    var keyword by remember { mutableStateOf("") }
    var results by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var searching by remember { mutableStateOf(false) }
    var searched by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var submittedKeyword by remember { mutableStateOf("") }

    val scope = rememberCoroutineScope()
    val focusManager = LocalFocusManager.current
    val focusRequester = remember { FocusRequester() }
    val widthClass = rememberWidthClass()
    val columns = widthClass.posterColumns
    val scopeCount = sites.count { it.playable && it.declaredSearch }

    LaunchedEffect(Unit) {
        runCatching { focusRequester.requestFocus() }
    }

    fun doSearch() {
        val kw = keyword.trim()
        if (kw.isEmpty() || searching) return
        focusManager.clearFocus()
        scope.launch {
            searching = true
            searched = true
            message = null
            results = emptyList()
            submittedKeyword = kw
            try {
                val finalList = container.repo.searchAll(sites, kw) { partial ->
                    withContext(Dispatchers.Main) {
                        val existing = results.mapTo(HashSet()) { "${it.sourceKey}#${it.id}" }
                        val fresh = partial.filter { "${it.sourceKey}#${it.id}" !in existing }
                        if (fresh.isNotEmpty()) {
                            results = results + fresh
                            container.rememberItems(results)
                        }
                    }
                }
                // 收尾时按「标题完全一致」重排一次
                val merged = LinkedHashMap<String, VodItem>()
                results.forEach { merged["${it.sourceKey}#${it.id}"] = it }
                finalList.forEach { merged["${it.sourceKey}#${it.id}"] = it }
                results = merged.values.sortedByDescending { it.title.trim() == kw }
                container.rememberItems(results)
            } catch (t: Throwable) {
                message = "搜索出错：${t.message ?: t.javaClass.simpleName}"
            } finally {
                searching = false
            }
        }
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "搜索",
                subtitle = when {
                    scopeCount > 0 -> "在 $scopeCount 个站点中搜索"
                    sites.isEmpty() -> "先去首页添加订阅"
                    else -> "当前没有可搜索的站点"
                },
            )
        },
        bottomBar = bottomBar,
    ) {
        Column(modifier = Modifier.fillMaxSize()) {
            SearchField(
                value = keyword,
                onValueChange = { keyword = it },
                onSearch = { doSearch() },
                modifier = Modifier.padding(horizontal = Space.screenH),
                enabled = !searching,
                loading = searching,
                focusRequester = focusRequester,
            )

            message?.let {
                InlineNote(
                    text = it,
                    tone = CatClaw.colors.danger,
                    modifier = Modifier.padding(horizontal = Space.screenH, vertical = Space.sm),
                )
            }

            when {
                searching && results.isEmpty() -> {
                    Column(modifier = Modifier.padding(Space.screenH)) {
                        Row(
                            verticalAlignment = androidx.compose.ui.Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        ) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(14.dp),
                                strokeWidth = 2.dp,
                                color = CatClaw.colors.textTertiary,
                            )
                            Text(
                                text = "正在搜索「$submittedKeyword」…",
                                style = MaterialTheme.typography.labelMedium,
                                color = CatClaw.colors.textTertiary,
                            )
                        }
                        Spacer(Modifier.height(Space.md))
                        PosterGridSkeleton(columns = columns, rows = 2)
                    }
                }

                results.isNotEmpty() -> {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = Space.screenH, vertical = Space.sm),
                        verticalAlignment = androidx.compose.ui.Alignment.CenterVertically,
                    ) {
                        Text(
                            text = "共 ${results.size} 条结果",
                            style = MaterialTheme.typography.labelMedium,
                            color = CatClaw.colors.textTertiary,
                        )
                        if (searching) {
                            Spacer(Modifier.width(Space.sm))
                            CircularProgressIndicator(
                                modifier = Modifier.size(12.dp),
                                strokeWidth = 2.dp,
                                color = CatClaw.colors.textTertiary,
                            )
                            Spacer(Modifier.width(Space.xs))
                            Text(
                                text = "仍在搜索…",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textTertiary,
                            )
                        }
                    }
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(columns),
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(
                            start = Space.screenH,
                            end = Space.screenH,
                            bottom = Space.xl,
                        ),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                        verticalArrangement = Arrangement.spacedBy(14.dp),
                    ) {
                        items(results, key = { "${it.sourceKey}#${it.id}" }) { item ->
                            PosterCard(
                                item = item,
                                onClick = { onOpenItem(item) },
                                showSource = true,
                            )
                        }
                    }
                }

                searched && !searching -> {
                    EmptyState(
                        icon = Icons.Default.Search,
                        title = "没有搜到「$submittedKeyword」",
                        description = "试试片名全称，或在源配置里换一个站点",
                    )
                }

                else -> {
                    EmptyState(
                        icon = Icons.Default.Search,
                        title = "搜索全站影视",
                        description = if (scopeCount > 0) {
                            "已接入 $scopeCount 个可搜索站点，输入片名开始"
                        } else {
                            "先在首页添加 TVBox / 影视仓订阅"
                        },
                    )
                }
            }
        }
    }
}
