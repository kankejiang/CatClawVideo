package com.catclaw.video.ui

import android.content.pm.PackageManager
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Clear
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Star
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.ListSkeleton
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 搜索页：跨源检索。
 *
 * <p>空查询时是「搜索历史 + 可搜索站点」；回车即搜，结果按行卡片展示，
 * 并标出来源站点（同名片在多源下必须能区分）。</p>
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SearchScreen(
    container: AppContainer,
    bottomBar: (@Composable () -> Unit)?,
    landscape: Boolean,
    onOpenItem: (VodItem) -> Unit,
) {
    val context = LocalContext.current
    val sites by container.sites.collectAsStateWithLifecycle()
    var keyword by remember { mutableStateOf("") }
    var results by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var searching by remember { mutableStateOf(false) }
    var searched by remember { mutableStateOf(false) }
    /** 结果区按站点过滤：null = 全部（TVBox FastSearch 的站点筛选）。 */
    var resultSiteKey by remember { mutableStateOf<String?>(null) }
    /** 搜索视图（TVBox SEARCH_VIEW）：false = 列表，true = 缩略图网格。 */
    var gridView by remember { mutableStateOf(Prefs.searchGridView(context)) }
    var message by remember { mutableStateOf<String?>(null) }
    var submittedKeyword by remember { mutableStateOf("") }
    var history by remember { mutableStateOf(Prefs.searchHistory(context)) }
    /** 网盘/设置中心目录栈（vod_tag=folder/cover）。 */
    var folderTrail by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var folderItems by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var folderLoading by remember { mutableStateOf(false) }
    var folderEpoch by remember { mutableStateOf(0) }

    val scope = rememberCoroutineScope()
    val snackbar = LocalSnackbar.current
    val focusRequester = remember { FocusRequester() }
    val keyboardController = LocalSoftwareKeyboardController.current
    val hasTouchScreen = remember {
        context.packageManager.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN)
    }
    // 电视盒子通常没有触摸屏/输入法：默认展开内置键盘，保证遥控器能输入
    var showBuiltInKeyboard by remember { mutableStateOf(!hasTouchScreen) }
    // 参与搜索的站点：可在「可搜索站点」里点选过滤（对齐 TVBox SOURCES_FOR_SEARCH）
    val allSearchableSites = remember(sites) {
        sites.filter { it.playable && it.declaredSearch }
    }
    var selectedSiteKeys by remember { mutableStateOf(Prefs.searchSiteKeys(context)) }
    val searchableSites = remember(allSearchableSites, selectedSiteKeys) {
        if (selectedSiteKeys.isEmpty()) {
            allSearchableSites
        } else {
            allSearchableSites.filter { it.key in selectedSiteKeys }
                .ifEmpty { allSearchableSites }
        }
    }
    val siteNameByKey = remember(sites) { sites.associate { it.key to it.name } }

    fun toggleSearchSite(key: String) {
        val all = allSearchableSites.mapTo(HashSet()) { it.key }
        val current = if (selectedSiteKeys.isEmpty()) all else selectedSiteKeys
        val next = if (key in current) current - key else current + key
        if (next.isEmpty()) {
            snackbar.show("至少保留一个搜索站点")
            return
        }
        selectedSiteKeys = if (next == all) emptySet() else next
        Prefs.setSearchSiteKeys(context, selectedSiteKeys)
    }

    LaunchedEffect(Unit) {
        runCatching { focusRequester.requestFocus() }
        if (!hasTouchScreen) keyboardController?.hide()
    }

    fun loadFolder(item: VodItem) {
        val site = sites.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            snackbar.show("找不到该目录所属的站点")
            return
        }
        val epoch = ++folderEpoch
        folderLoading = true
        folderItems = emptyList()
        scope.launch {
            val got = runCatching {
                container.repo.getItems(site, VodCategory(item.id, item.title), 1, emptyMap())
            }.getOrDefault(emptyList())
            if (epoch != folderEpoch) return@launch
            folderItems = got
            folderLoading = false
            if (got.isEmpty()) snackbar.show("「${item.title}」为空或需要登录")
        }
    }

    fun openFolder(item: VodItem) {
        folderTrail = folderTrail + item
        loadFolder(item)
    }

    fun closeFolder() {
        folderEpoch++
        val trail = folderTrail.dropLast(1)
        folderTrail = trail
        val parent = trail.lastOrNull()
        if (parent == null) {
            folderItems = emptyList()
            folderLoading = false
        } else {
            loadFolder(parent)
        }
    }

    fun openResult(item: VodItem) {
        if (item.action.isNotBlank()) {
            val site = sites.firstOrNull { it.key == item.sourceKey } ?: return
            scope.launch {
                snackbar.show("正在执行「${item.title}」…")
                val result = runCatching { container.repo.runAction(site, item) }.getOrNull()
                snackbar.show(
                    if (result.isNullOrBlank()) "该入口需要在对应站点首页执行"
                    else "已执行「${item.title}」"
                )
            }
            return
        }
        if (item.tag == "folder" || item.tag == "cover") {
            openFolder(item)
            return
        }
        onOpenItem(item)
    }

    fun doSearch(raw: String) {
        val kw = raw.trim()
        if (kw.isEmpty() || searching) return
        if (searchableSites.isEmpty()) {
            message = "当前没有可搜索的站点，请先在源配置里添加订阅"
            searched = true
            return
        }
        folderEpoch++
        folderTrail = emptyList()
        folderItems = emptyList()
        folderLoading = false
        resultSiteKey = null
        keyword = kw
        scope.launch {
            searching = true
            searched = true
            message = null
            results = emptyList()
            submittedKeyword = kw
            Prefs.addSearchHistory(context, kw)
            history = Prefs.searchHistory(context)
            try {
                val finalList = container.repo.searchAll(searchableSites, kw) { partial ->
                    withContext(Dispatchers.Main) {
                        val existing = results.mapTo(HashSet()) { "${it.sourceKey}#${it.id}" }
                        val fresh = partial.filter { "${it.sourceKey}#${it.id}" !in existing }
                        if (fresh.isNotEmpty()) {
                            results = results + fresh
                            container.rememberItems(results)
                        }
                    }
                }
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

    var hotWords by remember { mutableStateOf<List<String>>(emptyList()) }
    val emptyListState = rememberLazyListState()

    LaunchedEffect(Unit) {
        hotWords = com.catclaw.video.data.douban.DoubanApi.hotWords()
    }
    // 热词是异步插入到列表顶部的：LazyColumn 会保持「搜索历史」锚点不动，
    // 结果就是热词藏在可视区上方。加载完成后回到顶部。
    LaunchedEffect(hotWords) {
        if (hotWords.isNotEmpty() && keyword.isBlank()) {
            runCatching { emptyListState.scrollToItem(0) }
        }
    }

    // 豆瓣热门 / 其他页发起的「立即搜索」
    val pendingSearch by container.pendingSearch.collectAsStateWithLifecycle()
    LaunchedEffect(pendingSearch?.id) {
        val req = pendingSearch ?: return@LaunchedEffect
        doSearch(req.keyword)
        container.consumeSearch(req.id)
    }

    CatClawScreen(
        topBar = {
            if (!landscape) {
                CatClawTopBar(
                    title = "搜索",
                    subtitle = when {
                        searchableSites.isNotEmpty() -> "在 ${searchableSites.size} 个站点中搜索"
                        sites.isEmpty() -> "先去首页添加订阅"
                        else -> "当前没有可搜索的站点"
                    },
                )
            }
        },
        bottomBar = bottomBar,
    ) {
        Column(modifier = Modifier.fillMaxSize().imePadding()) {
            SearchBox(
                value = keyword,
                onValueChange = {
                    keyword = it
                    if (it.isBlank()) {
                        results = emptyList()
                        searched = false
                        searching = false
                    }
                },
                onSearch = {
                    doSearch(keyword)
                    keyboardController?.hide()
                },
                focusRequester = focusRequester,
                showBuiltInKeyboard = showBuiltInKeyboard,
                onToggleKeyboard = {
                    val next = !showBuiltInKeyboard
                    showBuiltInKeyboard = next
                    if (next) {
                        keyboardController?.hide()
                    } else {
                        runCatching { focusRequester.requestFocus() }
                        keyboardController?.show()
                    }
                },
                modifier = Modifier.padding(horizontal = Space.screenH),
            )

            message?.let {
                Text(
                    text = it,
                    style = MaterialTheme.typography.labelMedium,
                    color = CatClaw.colors.danger,
                    modifier = Modifier.padding(horizontal = Space.screenH, vertical = Space.sm),
                )
            }

            Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
            when {
                keyword.isBlank() -> {
                    LazyColumn(
                        state = emptyListState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(
                            start = Space.screenH,
                            end = Space.screenH,
                            top = Space.lg,
                            bottom = Space.xl,
                        ),
                        verticalArrangement = Arrangement.spacedBy(Space.lg),
                    ) {
                        if (hotWords.isNotEmpty()) {
                            item(key = "hot-head") {
                                Row(verticalAlignment = Alignment.Bottom) {
                                    Text(
                                        text = "热门搜索",
                                        style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                                        color = CatClaw.colors.textPrimary,
                                    )
                                    Spacer(Modifier.width(Space.sm))
                                    Text(
                                        text = "DOUBAN",
                                        style = MaterialTheme.typography.labelSmall.copy(
                                            fontFamily = FontFamily.Monospace,
                                        ),
                                        color = CatClaw.colors.textTertiary,
                                    )
                                }
                            }
                            item(key = "hot-tags") {
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                                ) {
                                    hotWords.take(12).forEach { word ->
                                        Text(
                                            text = word,
                                            style = MaterialTheme.typography.labelMedium,
                                            color = CatClaw.colors.textSecondary,
                                            maxLines = 1,
                                            modifier = Modifier
                                                .clip(RoundedCornerShape(RadiusPill))
                                                .background(CatClaw.colors.surface)
                                                .border(1.dp, CatClaw.colors.hairline, RoundedCornerShape(RadiusPill))
                                                .focusRing(RoundedCornerShape(RadiusPill), scaleOnFocus = false)
                                                .clickableNoRipple { doSearch(word) }
                                                .padding(horizontal = Space.md, vertical = 6.dp),
                                        )
                                    }
                                }
                            }
                        }

                        if (history.isNotEmpty()) {
                            item(key = "history-head") {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text(
                                        text = "搜索历史",
                                        style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                                        color = CatClaw.colors.textPrimary,
                                        modifier = Modifier.weight(1f),
                                    )
                                    GhostButton(text = "清空", onClick = {
                                        Prefs.clearSearchHistory(context)
                                        history = emptyList()
                                    })
                                }
                            }
                            item(key = "history-tags") {
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                                ) {
                                    history.forEach { q ->
                                        Row(
                                            modifier = Modifier
                                                .height(30.dp)
                                                .clip(RoundedCornerShape(RadiusPill))
                                                .background(CatClaw.colors.surface)
                                                .border(1.dp, CatClaw.colors.hairline, RoundedCornerShape(RadiusPill))
                                                .padding(start = Space.md, end = Space.xs),
                                            verticalAlignment = Alignment.CenterVertically,
                                        ) {
                                            Text(
                                                text = q,
                                                style = MaterialTheme.typography.labelMedium,
                                                color = CatClaw.colors.textSecondary,
                                                modifier = Modifier.clickableNoRipple { doSearch(q) },
                                            )
                                            Spacer(Modifier.width(Space.xs))
                                            Box(
                                                modifier = Modifier
                                                    .size(20.dp)
                                                    .clip(RoundedCornerShape(RadiusPill))
                                                    .clickableNoRipple {
                                                        Prefs.removeSearchHistory(context, q)
                                                        history = Prefs.searchHistory(context)
                                                    },
                                                contentAlignment = Alignment.Center,
                                            ) {
                                                Icon(
                                                    Icons.Default.Clear,
                                                    contentDescription = "删除",
                                                    tint = CatClaw.colors.textTertiary,
                                                    modifier = Modifier.size(12.dp),
                                                )
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        item(key = "sites-head") {
                            Row(verticalAlignment = Alignment.Bottom) {
                                Text(
                                    text = "可搜索站点",
                                    style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                                    color = CatClaw.colors.textPrimary,
                                )
                                Spacer(Modifier.width(Space.sm))
                                Text(
                                    text = if (selectedSiteKeys.isEmpty()) {
                                        "${allSearchableSites.size} SOURCES"
                                    } else {
                                        "${searchableSites.size}/${allSearchableSites.size} SOURCES"
                                    },
                                    style = MaterialTheme.typography.labelSmall.copy(
                                        fontFamily = FontFamily.Monospace,
                                    ),
                                    color = CatClaw.colors.textTertiary,
                                )
                                Spacer(Modifier.weight(1f))
                                if (selectedSiteKeys.isNotEmpty()) {
                                    GhostButton(text = "全选", onClick = {
                                        selectedSiteKeys = emptySet()
                                        Prefs.setSearchSiteKeys(context, emptySet())
                                    })
                                }
                            }
                        }
                        item(key = "sites-tags") {
                            if (allSearchableSites.isEmpty()) {
                                Text(
                                    text = "当前订阅没有声明站内搜索接口，仍可尝试搜索（部分站点会兜底检索）。",
                                    style = MaterialTheme.typography.bodySmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                            } else {
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                                ) {
                                    allSearchableSites.take(16).forEach { site ->
                                        val active = selectedSiteKeys.isEmpty() || site.key in selectedSiteKeys
                                        Text(
                                            text = site.name,
                                            style = MaterialTheme.typography.labelSmall,
                                            color = if (active) {
                                                CatClaw.colors.textPrimary
                                            } else {
                                                CatClaw.colors.textTertiary
                                            },
                                            maxLines = 1,
                                            modifier = Modifier
                                                .clip(RoundedCornerShape(6.dp))
                                                .background(
                                                    if (active) {
                                                        CatClaw.colors.surfaceElevated
                                                    } else {
                                                        CatClaw.colors.surface
                                                    }
                                                )
                                                .border(
                                                    1.dp,
                                                    if (active) CatClaw.colors.brand.copy(alpha = 0.5f)
                                                    else CatClaw.colors.hairline,
                                                    RoundedCornerShape(6.dp),
                                                )
                                                .focusRing(RoundedCornerShape(6.dp), scaleOnFocus = false)
                                                .clickableNoRipple { toggleSearchSite(site.key) }
                                                .padding(horizontal = 9.dp, vertical = 5.dp),
                                        )
                                    }
                                }
                                Spacer(Modifier.height(Space.xs))
                                Text(
                                    text = "点击站点可切换是否参与本次搜索",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                            }
                        }
                        if (history.isEmpty()) {
                            item(key = "hint") {
                                EmptyState(
                                    icon = Icons.Default.Search,
                                    title = "搜索全站影视",
                                    description = if (searchableSites.isNotEmpty()) {
                                        "已接入 ${searchableSites.size} 个可搜索站点，输入片名开始"
                                    } else {
                                        "先在源配置里添加 TVBox / 影视仓订阅"
                                    },
                                    compact = true,
                                )
                            }
                        }
                    }
                }

                folderTrail.isNotEmpty() -> {
                    Column(modifier = Modifier.fillMaxSize()) {
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(horizontal = Space.sm, vertical = Space.sm),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            IconButton(onClick = { closeFolder() }) {
                                Icon(
                                    Icons.AutoMirrored.Filled.ArrowBack,
                                    contentDescription = "返回",
                                    tint = CatClaw.colors.textPrimary,
                                )
                            }
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = folderTrail.last().title,
                                    style = MaterialTheme.typography.titleSmall.copy(
                                        fontWeight = FontWeight.Bold,
                                    ),
                                    color = CatClaw.colors.textPrimary,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                Text(
                                    text = if (folderLoading) "加载中…" else "共 ${folderItems.size} 项",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                            }
                        }
                        when {
                            folderLoading -> Box(
                                modifier = Modifier.fillMaxSize(),
                                contentAlignment = Alignment.Center,
                            ) {
                                CircularProgressIndicator(color = CatClaw.colors.brand)
                            }
                            folderItems.isEmpty() -> EmptyState(
                                icon = Icons.Default.Search,
                                title = "目录为空",
                                description = "该目录没有内容，或需要先在对应站点登录",
                                compact = true,
                            )
                            else -> LazyColumn(
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(
                                    start = Space.screenH,
                                    end = Space.screenH,
                                    bottom = Space.xl,
                                ),
                                verticalArrangement = Arrangement.spacedBy(Space.sm),
                            ) {
                                items(folderItems.distinctBySourceKey(), key = { "${it.sourceKey}#${it.id}" }) { item ->
                                    SearchResultRow(item = item, onClick = { openResult(item) })
                                }
                            }
                        }
                    }
                }

                searching && results.isEmpty() -> {
                    Column(modifier = Modifier.padding(Space.screenH)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        ) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(14.dp),
                                strokeWidth = 2.dp,
                                color = CatClaw.colors.textTertiary,
                            )
                            Text(
                                text = "正在跨源检索「$submittedKeyword」…",
                                style = MaterialTheme.typography.labelMedium,
                                color = CatClaw.colors.textTertiary,
                            )
                        }
                        Spacer(Modifier.height(Space.md))
                        ListSkeleton(rows = 5, thumbWidth = 58.dp)
                    }
                }

                results.isNotEmpty() -> {
                    val resultGroups = results.groupBy { it.sourceKey }
                    // 去重：跨源聚合时同一站点可能给出重复条目，Lazy key 冲突会直接崩
                    val visibleResults = (
                        if (resultSiteKey == null) {
                            results
                        } else {
                            results.filter { it.sourceKey == resultSiteKey }
                        }
                        ).distinctBySourceKey()
                    Column(modifier = Modifier.fillMaxSize()) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(horizontal = Space.screenH, vertical = Space.sm),
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(
                                    text = if (resultSiteKey == null) {
                                        "找到 ${results.size} 个结果"
                                    } else {
                                        "筛选后 ${visibleResults.size} / ${results.size} 个结果"
                                    },
                                    style = MaterialTheme.typography.labelMedium,
                                    color = CatClaw.colors.textSecondary,
                                )
                                if (searching) {
                                    Spacer(Modifier.width(Space.sm))
                                    CircularProgressIndicator(
                                        modifier = Modifier.size(12.dp),
                                        strokeWidth = 2.dp,
                                        color = CatClaw.colors.textTertiary,
                                    )
                                }
                                Spacer(Modifier.weight(1f))
                                // TVBox「搜索视图」：列表 / 缩略图，选择会记住
                                TextButton(
                                    onClick = {
                                        gridView = !gridView
                                        Prefs.setSearchGridView(context, gridView)
                                    },
                                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp),
                                ) {
                                    Text(
                                        text = if (gridView) "列表" else "缩略图",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = CatClaw.colors.brand,
                                    )
                                }
                            }
                            if (resultGroups.size > 1) {
                                Spacer(Modifier.height(Space.xs))
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                    verticalArrangement = Arrangement.spacedBy(Space.xs),
                                ) {
                                    CatClawChip(
                                        text = "全部 ${results.size}",
                                        selected = resultSiteKey == null,
                                        onClick = { resultSiteKey = null },
                                    )
                                    resultGroups.forEach { (key, list) ->
                                        CatClawChip(
                                            text = "${siteNameByKey[key] ?: key} ${list.size}",
                                            selected = resultSiteKey == key,
                                            onClick = { resultSiteKey = key },
                                        )
                                    }
                                }
                            }
                        }
                        if (gridView) {
                            LazyVerticalGrid(
                                columns = GridCells.Adaptive(minSize = 104.dp),
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(
                                    start = Space.screenH,
                                    end = Space.screenH,
                                    bottom = Space.xl,
                                ),
                                horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                verticalArrangement = Arrangement.spacedBy(Space.sm),
                            ) {
                                items(
                                    count = visibleResults.size,
                                    key = { "${visibleResults[it].sourceKey}#${visibleResults[it].id}" },
                                ) { index ->
                                    val item = visibleResults[index]
                                    SearchResultCard(item = item, onClick = { openResult(item) })
                                }
                            }
                        } else {
                            LazyColumn(
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(
                                    start = Space.screenH,
                                    end = Space.screenH,
                                    bottom = Space.xl,
                                ),
                                verticalArrangement = Arrangement.spacedBy(Space.sm),
                            ) {
                                items(visibleResults, key = { "${it.sourceKey}#${it.id}" }) { item ->
                                    SearchResultRow(
                                        item = item,
                                        onClick = {
                                            openResult(item)
                                        },
                                    )
                                }
                            }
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
            }
            }

            if (showBuiltInKeyboard) {
                InAppKeyboard(
                    landscape = landscape,
                    onKey = { ch ->
                        if (keyword.length < 40) keyword += ch
                    },
                    onBackspace = { keyword = keyword.dropLast(1) },
                    onClear = {
                        keyword = ""
                        results = emptyList()
                        searched = false
                        folderTrail = emptyList()
                        folderItems = emptyList()
                        folderEpoch++
                    },
                    onSearch = {
                        doSearch(keyword)
                        showBuiltInKeyboard = false
                    },
                )
            }
        }
    }
}

private val RadiusPill = 999.dp

@Composable
private fun SearchBox(
    value: String,
    onValueChange: (String) -> Unit,
    onSearch: () -> Unit,
    focusRequester: FocusRequester,
    showBuiltInKeyboard: Boolean,
    onToggleKeyboard: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = modifier
            .fillMaxWidth()
            .height(46.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .focusRequester(focusRequester),
        singleLine = true,
        readOnly = showBuiltInKeyboard, // 内置键盘接管输入，避免系统输入法抢占
        textStyle = MaterialTheme.typography.bodyMedium.copy(color = colors.textPrimary),
        cursorBrush = SolidColor(colors.brand),
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { onSearch() }),
        decorationBox = { inner ->
            Row(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(horizontal = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Icon(
                    Icons.Default.Search,
                    contentDescription = null,
                    tint = colors.textTertiary,
                    modifier = Modifier.size(18.dp),
                )
                Spacer(Modifier.width(9.dp))
                Box(modifier = Modifier.weight(1f), contentAlignment = Alignment.CenterStart) {
                    if (value.isEmpty()) {
                        Text(
                            text = "搜索影片、演员、站点…",
                            style = MaterialTheme.typography.bodyMedium,
                            color = colors.textTertiary,
                        )
                    }
                    inner()
                }
                Box(
                    modifier = Modifier
                        .size(28.dp)
                        .clip(RoundedCornerShape(RadiusPill))
                        .clickableNoRipple { onToggleKeyboard() },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        Icons.Default.Keyboard,
                        contentDescription = if (showBuiltInKeyboard) "收起内置键盘" else "内置键盘",
                        tint = if (showBuiltInKeyboard) colors.brand else colors.textSecondary,
                        modifier = Modifier.size(17.dp),
                    )
                }
                if (value.isNotEmpty()) {
                    Box(
                        modifier = Modifier
                            .size(26.dp)
                            .clip(RoundedCornerShape(RadiusPill))
                            .background(colors.surfaceElevated)
                            .clickableNoRipple { onValueChange("") },
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(
                            Icons.Default.Clear,
                            contentDescription = "清空",
                            tint = colors.textSecondary,
                            modifier = Modifier.size(14.dp),
                        )
                    }
                }
            }
        },
    )
}

@Composable
private fun InAppKeyboard(
    landscape: Boolean,
    onKey: (String) -> Unit,
    onBackspace: () -> Unit,
    onClear: () -> Unit,
    onSearch: () -> Unit,
) {
    val colors = CatClaw.colors
    val keyHeight = if (landscape) 28.dp else 38.dp
    val rows = if (landscape) KeyboardRows.drop(1) else KeyboardRows
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(colors.surfaceSunken)
            .drawBehind {
                drawLine(
                    color = colors.hairline,
                    start = Offset(0f, 0f),
                    end = Offset(size.width, 0f),
                    strokeWidth = 1.dp.toPx(),
                )
            }
            .padding(horizontal = Space.screenH, vertical = Space.sm),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        rows.forEach { row ->
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                row.forEach { ch ->
                    KeyboardKey(
                        label = ch,
                        modifier = Modifier.weight(1f).height(keyHeight),
                        onClick = { onKey(ch) },
                    )
                }
                repeat(10 - row.size) {
                    Spacer(Modifier.weight(1f))
                }
            }
        }
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            KeyboardKey("清空", Modifier.weight(1.6f).height(keyHeight), onClear, secondary = true)
            KeyboardKey("空格", Modifier.weight(3f).height(keyHeight), { onKey(" ") })
            KeyboardKey("删除", Modifier.weight(1.6f).height(keyHeight), onBackspace, secondary = true)
            KeyboardKey("搜索", Modifier.weight(1.8f).height(keyHeight), onSearch, primary = true)
        }
    }
}

@Composable
private fun KeyboardKey(
    label: String,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
    primary: Boolean = false,
    secondary: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(6.dp)
    Box(
        modifier = modifier
            .clip(shape)
            .then(
                if (primary) {
                    Modifier.background(
                        Brush.horizontalGradient(listOf(colors.brand, colors.brandSecondary)),
                        shape,
                    )
                } else {
                    Modifier.background(if (secondary) colors.surface else colors.surfaceElevated, shape)
                        .border(1.dp, colors.hairline, shape)
                }
            )
            .focusRing(shape)
            .clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold,
            ),
            color = if (primary) colors.onBrand else colors.textPrimary,
            textAlign = TextAlign.Center,
            maxLines = 1,
        )
    }
}

private val KeyboardRows = listOf(
    "1234567890".map { it.toString() },
    "qwertyuiop".map { it.toString() },
    "asdfghjkl".map { it.toString() },
    "zxcvbnm".map { it.toString() },
)

@Composable
private fun SearchResultRow(item: VodItem, onClick: () -> Unit) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(10.dp),
    ) {
        CoverImage(
            url = item.cover,
            contentDescription = item.title,
            modifier = Modifier
                .width(58.dp)
                .aspectRatio(Sizes.posterAspect)
                .clip(RoundedCornerShape(8.dp)),
        )
        Spacer(Modifier.width(11.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = item.title,
                style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Spacer(Modifier.height(3.dp))
            val meta = listOfNotNull(
                item.year?.takeIf { it.isNotBlank() },
                item.area?.takeIf { it.isNotBlank() },
                item.category?.takeIf { it.isNotBlank() },
                item.remarks?.takeIf { it.isNotBlank() },
            ).joinToString(" · ")
            if (meta.isNotBlank()) {
                Text(
                    text = meta,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Column(
            horizontalAlignment = Alignment.End,
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            if (!item.siteName.isNullOrBlank()) {
                Text(
                    text = item.siteName,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                    maxLines = 1,
                    modifier = Modifier
                        .clip(RoundedCornerShape(5.dp))
                        .border(1.dp, colors.hairline, RoundedCornerShape(5.dp))
                        .padding(horizontal = 5.dp, vertical = 1.dp),
                )
            }
            if (item.score > 0) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(
                        Icons.Default.Star,
                        contentDescription = null,
                        tint = colors.brandSecondary,
                        modifier = Modifier.size(10.dp),
                    )
                    Spacer(Modifier.width(2.dp))
                    Text(
                        text = "%.1f".format(item.score),
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontWeight = FontWeight.Bold,
                        ),
                        color = colors.brandSecondary,
                    )
                }
            }
        }
    }
}

/** 缩略图视图下的搜索结果卡片（TVBox SEARCH_VIEW = 1）。 */
@Composable
private fun SearchResultCard(item: VodItem, onClick: () -> Unit) {
    val colors = CatClaw.colors
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(8.dp),
    ) {
        CoverImage(
            url = item.cover,
            contentDescription = item.title,
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(Sizes.posterAspect)
                .clip(RoundedCornerShape(8.dp)),
        )
        Spacer(Modifier.height(6.dp))
        Text(
            text = item.title,
            style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
            color = colors.textPrimary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
        val meta = listOfNotNull(
            item.remarks?.takeIf { it.isNotBlank() },
            item.siteName?.takeIf { it.isNotBlank() },
        ).joinToString(" · ")
        if (meta.isNotBlank()) {
            Spacer(Modifier.height(2.dp))
            Text(
                text = meta,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}
