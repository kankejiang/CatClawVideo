package com.catclaw.video.ui

import android.net.Uri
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
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.QrCode2
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.AlertDialog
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
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.subscription.LocalCatBundleStore
import com.catclaw.video.data.subscription.LocalImportKind
import com.catclaw.video.data.subscription.LocalSubscriptionStore
import com.catclaw.video.data.subscription.PythonSource
import com.catclaw.video.data.subscription.SubscriptionRef
import com.catclaw.video.data.subscription.TvBoxConfigParser
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawConfirmDialog
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTextField
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CountTag
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.InlineNote
import com.catclaw.video.ui.components.LinePickerSheet
import com.catclaw.video.ui.components.LocalFilePickerSheet
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.Panel
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.PushDialog
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.StatusDot
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.components.typeLabel
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.CenteredContent
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import java.io.File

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
    val context = LocalContext.current
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()

    var input by remember { mutableStateOf("") }
    var nameInput by remember { mutableStateOf("") }
    /** 表单里当前自动填写的名字属于哪条订阅；换地址/换源时清掉，避免把旧名字带给新订阅。 */
    var autoFilledNameUrl by remember { mutableStateOf<String?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var query by remember { mutableStateOf("") }
    var pendingLineUrl by remember { mutableStateOf<String?>(null) }
    var pendingName by remember { mutableStateOf<String?>(null) }
    var pendingAutoFillName by remember { mutableStateOf(false) }
    var pendingLines by remember { mutableStateOf<List<TvBoxConfigParser.SubscriptionLine>>(emptyList()) }
    var showLinePicker by remember { mutableStateOf(false) }
    var deleteTarget by remember { mutableStateOf<VideoDatabase.SubscriptionRow?>(null) }
    var pythonDeleteTarget by remember { mutableStateOf<PythonSource?>(null) }
    var renameTarget by remember { mutableStateOf<VideoDatabase.SubscriptionRow?>(null) }
    var renameInput by remember { mutableStateOf("") }
    var renameError by remember { mutableStateOf<String?>(null) }
    var renameBusy by remember { mutableStateOf(false) }
    var showPushDialog by remember { mutableStateOf(false) }
    var showLocalFilePicker by remember { mutableStateOf(false) }
    /** 正在读取系统文件选择器返回的本地订阅文件。 */
    var importingLocal by remember { mutableStateOf(false) }
    /** 正在切换订阅源（加载 / 探测 / 切换已保存订阅）；对应行的按钮转圈并防止重复点击。 */
    var loadingSourceUrl by remember { mutableStateOf<String?>(null) }
    /** 正在切换站点：目标站点 key / 名称，用于行内转圈与提示。 */
    var switchingSiteKey by remember { mutableStateOf<String?>(null) }
    var switchingSiteName by remember { mutableStateOf<String?>(null) }
    /** 本地导入失败的说明（文件不对 / 读不出来），与加载失败的 [error] 分开显示。 */
    var importError by remember { mutableStateOf<String?>(null) }
    var sourceKindTab by remember { mutableStateOf(SourceKindTab.Vod) }
    var liveUrls by remember { mutableStateOf(Prefs.liveUrls(context)) }
    var liveInput by remember { mutableStateOf("") }
    var liveError by remember { mutableStateOf<String?>(null) }
    var activeLiveUrl by remember { mutableStateOf(Prefs.liveActiveUrl(context)) }
    /** 用户手动改过输入框后，启动恢复的 activeSubscriptionUrl 不能再覆盖。 */
    var inputDirty by remember { mutableStateOf(false) }

    val savedSubscriptions by container.savedSubscriptions.collectAsStateWithLifecycle()
    val activeSubscriptionUrl by container.activeSubscriptionUrl.collectAsStateWithLifecycle()
    val pythonSources by container.pythonSources.collectAsStateWithLifecycle()

    val filtered = remember(sites, query) {
        val kw = query.trim()
        if (kw.isEmpty()) sites else sites.filter { it.name.contains(kw, ignoreCase = true) }
    }
    val usableCount = sites.count { it.playable }

    suspend fun doLoad(
        rawUrl: String,
        lineIndex: Int,
        preferredName: String?,
        autoFillName: Boolean,
    ) {
        val result = container.loadSubscription(rawUrl, lineIndex, displayName = preferredName)
        message = result.fold(
            onSuccess = { list ->
                "已解析 ${list.size} 个站点（可用 ${list.count { it.playable }} 个）"
            },
            onFailure = { it.message ?: "解析失败" },
        )
        if (result.isSuccess) {
            val storedUrl = container.activeSubscriptionUrl.value ?: rawUrl
            input = storedUrl
            if (autoFillName && preferredName == null) {
                nameInput = container.savedSubscriptions.value
                    .firstOrNull { it.url == storedUrl }
                    ?.name
                    .orEmpty()
                autoFilledNameUrl = storedUrl
            }
        }
    }

    /** 先探测多仓：多仓必须让用户选线，单仓直接加载。 */
    suspend fun startLoad(
        rawUrl: String,
        preferredName: String? = null,
        autoFillName: Boolean = false,
    ) {
        message = null
        importError = null
        container.clearError()
        val hasLineMarker = rawUrl.contains("#line=", ignoreCase = true)
        val lines = runCatching { container.probeLines(rawUrl) }.getOrDefault(emptyList())
        if (lines.isNotEmpty() && !hasLineMarker) {
            pendingLineUrl = rawUrl
            pendingLines = lines
            pendingName = preferredName
            pendingAutoFillName = autoFillName
            showLinePicker = true
        } else {
            doLoad(rawUrl, -1, preferredName, autoFillName)
        }
    }

    /** 统一给订阅切换包一层忙碌态，避免连点重复加载；无论成功失败都收尾。 */
    suspend fun withSourceLoading(urlKey: String, block: suspend () -> Unit) {
        if (loadingSourceUrl != null) return
        loadingSourceUrl = urlKey
        try {
            block()
        } finally {
            loadingSourceUrl = null
        }
    }

    // 回填当前订阅：否则用户面对的是一张空表单，不知道现在加载的是哪一条订阅
    LaunchedEffect(Unit) {
        if (input.isBlank()) {
            container.lastSubscriptionUrl()?.let { input = it }
        }
    }
    // 手机扫码推送成功后，把新订阅地址回填到输入框，电视端也能看到刚刚生效的来源。
    // 只跟随订阅地址本身（不跟随 loading），避免用户在本地切换站点时冲掉正在输入的链接。
    LaunchedEffect(activeSubscriptionUrl) {
        val active = activeSubscriptionUrl?.takeIf { it.isNotBlank() } ?: return@LaunchedEffect
        if (autoFilledNameUrl != null && autoFilledNameUrl != active) {
            nameInput = ""
            autoFilledNameUrl = null
        }
        // 启动自动恢复可能持续很久；用户已经在输入新订阅时不要抢回输入框。
        if (!inputDirty || input.isBlank()) {
            input = active
            inputDirty = false
        }
    }

    // 自研文件选择器：第三方电视固件自带的 SAF 文件选择器会闪退，这里直接走 File API。
    fun importLocalFile(file: File) {
        scope.launch {
            importingLocal = true
            importError = null
            message = null
            val imported = container.importLocalSubscription(Uri.fromFile(file), file.name)
            importingLocal = false
            imported.fold(
                onSuccess = { imported ->
                    if (imported.kind == LocalImportKind.PythonSource) {
                        // Python 脚本进独立列表并默认启用，不替换当前订阅，也不打断正在看的站点
                        snackbar.show("已添加并启用 Python 源：${imported.displayName}")
                        message = "已添加并启用 Python 脚本源：${imported.displayName}，可在下方列表管理并到站点列表自由切换"
                        nameInput = ""
                        autoFilledNameUrl = null
                    } else {
                        val label = when (imported.kind) {
                            LocalImportKind.CatBundle -> "已读取本地猫源"
                            else -> "已读取本地订阅"
                        }
                        snackbar.show("$label：${imported.displayName}")
                        nameInput = imported.displayName
                        autoFilledNameUrl = null
                        withSourceLoading(imported.url) {
                            startLoad(imported.url, preferredName = imported.displayName, autoFillName = true)
                        }
                    }
                },
                onFailure = { importError = it.message ?: "导入本地订阅失败" },
            )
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
                    item(key = "source-kind-tabs") {
                        Row(
                            modifier = Modifier.padding(top = Space.sm),
                            horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        ) {
                            CatClawChip(
                                text = "点播源",
                                selected = sourceKindTab == SourceKindTab.Vod,
                                onClick = { sourceKindTab = SourceKindTab.Vod },
                            )
                            CatClawChip(
                                text = "直播源 ${liveUrls.size}",
                                selected = sourceKindTab == SourceKindTab.Live,
                                onClick = { sourceKindTab = SourceKindTab.Live },
                            )
                        }
                    }

                    if (sourceKindTab == SourceKindTab.Vod) {
                    item(key = "form") {
                        Panel(modifier = Modifier.padding(top = Space.sm)) {
                            Text(
                                text = "添加订阅",
                                style = MaterialTheme.typography.titleMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Spacer(Modifier.height(Space.xs))
                            Text(
                                text = "支持 TVBox / 影视仓订阅、单仓 json、MacCMS 接口；本地可导入 JSON/TXT、猫源 ZIP、独立 Python .py 源。",
                                style = MaterialTheme.typography.bodySmall,
                                color = CatClaw.colors.textTertiary,
                            )
                            Spacer(Modifier.height(Space.md))
                            CatClawTextField(
                                value = nameInput,
                                onValueChange = {
                                    nameInput = it.take(60)
                                    autoFilledNameUrl = null
                                },
                                placeholder = "订阅名称（可选）",
                                leadingIcon = Icons.Default.Edit,
                                helperText = "留空时按订阅地址自动命名",
                            )
                            Spacer(Modifier.height(Space.sm))
                            CatClawTextField(
                                value = input,
                                onValueChange = {
                                    if (autoFilledNameUrl != null && it.trim() != autoFilledNameUrl) {
                                        nameInput = ""
                                        autoFilledNameUrl = null
                                    }
                                    input = it
                                    inputDirty = true
                                },
                                placeholder = "https://example.com/tvbox.json",
                                leadingIcon = Icons.Default.Settings,
                                helperText = "已保存的订阅会在启动时自动恢复",
                            )
                            Spacer(Modifier.height(Space.md))
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                PrimaryButton(
                                    text = "加载订阅",
                                    onClick = {
                                        val url = input.trim()
                                        if (url.isNotEmpty()) {
                                            scope.launch {
                                                withSourceLoading(url) {
                                                    startLoad(
                                                        url,
                                                        preferredName = nameInput.trim().takeIf { it.isNotEmpty() },
                                                        autoFillName = true,
                                                    )
                                                }
                                            }
                                        }
                                    },
                                    enabled = input.isNotBlank(),
                                    loading = loadingSourceUrl != null,
                                )
                                if (input.isNotEmpty()) {
                                    Spacer(Modifier.width(Space.sm))
                                    GhostButton(text = "清空", enabled = loadingSourceUrl == null, onClick = {
                                        input = ""
                                        nameInput = ""
                                        autoFilledNameUrl = null
                                    })
                                }
                            }
                            if (loadingSourceUrl != null) {
                                Spacer(Modifier.height(Space.sm))
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    CircularProgressIndicator(
                                        modifier = Modifier.size(14.dp),
                                        strokeWidth = 2.dp,
                                        color = CatClaw.colors.brand,
                                    )
                                    Spacer(Modifier.width(Space.sm))
                                    Text(
                                        text = "正在切换订阅源，请稍候…",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = CatClaw.colors.textSecondary,
                                    )
                                }
                            }
                            Spacer(Modifier.height(Space.md))
                            SourceActionBanner(
                                icon = Icons.Default.FolderOpen,
                                title = if (importingLocal) "正在识别本地文件…" else "从本地导入订阅 / 猫源 / Python 源",
                                subtitle = "支持 JSON/TXT、含 index.js 的猫源 ZIP，以及独立 .py Python 爬虫",
                                trailingDescription = "从本地文件导入",
                                onClick = {
                                    if (!importingLocal) {
                                        importError = null
                                        showLocalFilePicker = true
                                    }
                                },
                            )
                            Spacer(Modifier.height(Space.sm))
                            SourceActionBanner(
                                icon = Icons.Default.QrCode2,
                                title = "手机扫码推送订阅",
                                subtitle = "电视上不好输地址？同一 Wi-Fi 下扫码，粘贴后一键推送到电视",
                                trailingDescription = "打开扫码推送",
                                onClick = { showPushDialog = true },
                            )
                            message?.let {
                                Spacer(Modifier.height(Space.sm))
                                Text(
                                    text = it,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = CatClaw.colors.success,
                                )
                            }
                            importError?.let {
                                Spacer(Modifier.height(Space.sm))
                                InlineNote(text = it, tone = CatClaw.colors.danger)
                            }
                            error?.let {
                                Spacer(Modifier.height(Space.sm))
                                InlineNote(text = it, tone = CatClaw.colors.danger)
                            }
                        }
                    }

                    if (savedSubscriptions.isNotEmpty()) {
                        item(key = "saved-header") {
                            SectionHeader(
                                title = "已保存的订阅",
                                subtitle = "共 ${savedSubscriptions.size} 条，点「使用」切换",
                                modifier = Modifier.padding(top = Space.md),
                            )
                        }
                        items(savedSubscriptions, key = { it.url }) { row ->
                            SavedSubscriptionRow(
                                row = row,
                                current = row.url == activeSubscriptionUrl,
                                loading = loadingSourceUrl == row.url,
                                enabled = loadingSourceUrl == null,
                                onUse = {
                                    scope.launch {
                                        withSourceLoading(row.url) { startLoad(row.url) }
                                    }
                                },
                                onEdit = {
                                    renameTarget = row
                                    renameInput = row.name
                                    renameError = null
                                },
                                onDelete = { deleteTarget = row },
                            )
                        }
                    }

                    // Python 脚本源独立成表：与订阅彻底分开，可同时启用多个
                    item(key = "python-header") {
                        SectionHeader(
                            title = "Python 脚本源",
                            subtitle = if (pythonSources.isEmpty()) {
                                "独立管理，不占订阅列表；可从本地导入 .py 文件"
                            } else {
                                "共 ${pythonSources.size} 个 · 已启用 ${pythonSources.count { it.enabled }} 个，可同时启用并自由切换站点"
                            },
                            modifier = Modifier.padding(top = Space.md),
                        )
                    }
                    if (pythonSources.isEmpty()) {
                        item(key = "python-empty") {
                            Text(
                                text = "还没有 Python 脚本源，点上方「从本地导入」选择 .py 文件即可添加。",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textTertiary,
                                modifier = Modifier.padding(horizontal = Space.xs),
                            )
                        }
                    } else {
                        items(pythonSources, key = { "py:${it.id}" }) { source ->
                            PythonSourceRow(
                                source = source,
                                onToggle = {
                                    scope.launch {
                                        container.setPythonSourceEnabled(source.id, !source.enabled)
                                        snackbar.show(
                                            if (source.enabled) "已停用 Python 源：${source.name}"
                                            else "已启用 Python 源：${source.name}，可在站点列表自由切换"
                                        )
                                    }
                                },
                                onDelete = { pythonDeleteTarget = source },
                            )
                        }
                    }

                    if (sites.isNotEmpty()) {
                        item(key = "sites-header") {
                            Column(modifier = Modifier.padding(top = Space.md)) {
                                SectionHeader(
                                    title = "站点",
                                    subtitle = if (switchingSiteName != null) {
                                        "正在切换到 ${switchingSiteName}…"
                                    } else {
                                        "点一下切换当前片源"
                                    },
                                )
                                if (switchingSiteKey != null) {
                                    Spacer(Modifier.height(Space.xs))
                                    Row(verticalAlignment = Alignment.CenterVertically) {
                                        CircularProgressIndicator(
                                            modifier = Modifier.size(14.dp),
                                            strokeWidth = 2.dp,
                                            color = CatClaw.colors.brand,
                                        )
                                        Spacer(Modifier.width(Space.sm))
                                        Text(
                                            text = "正在加载 ${switchingSiteName.orEmpty()} 的分类…",
                                            style = MaterialTheme.typography.labelSmall,
                                            color = CatClaw.colors.textSecondary,
                                        )
                                    }
                                }
                                Spacer(Modifier.height(Space.sm))
                                CatClawTextField(
                                    value = query,
                                    onValueChange = { query = it },
                                    placeholder = "搜索站点名",
                                    leadingIcon = Icons.Default.Search,
                                )
                            }
                        }

                        // 同 SitePickerSheet：业务 key 去重之外，UI 行 key 也带下标兜底，
                        // 避免任何外部配置的重复 key 在滚动进入视口时让 Compose 崩溃。
                        itemsIndexed(filtered, key = { index, site -> "$index:${site.key}" }) { _, site ->
                            SiteRow(
                                site = site,
                                selected = site.key == currentSite?.key,
                                switching = site.key == switchingSiteKey,
                                enabled = switchingSiteKey == null,
                                onClick = {
                                    if (switchingSiteKey == null) {
                                        if (!site.playable) {
                                            snackbar.show(site.statusNote ?: "该站点当前不可用")
                                        } else if (site.key == currentSite?.key) {
                                            snackbar.show("已经是当前片源")
                                        } else {
                                            scope.launch {
                                                switchingSiteKey = site.key
                                                switchingSiteName = site.name
                                                try {
                                                    // 换站在容器作用域里跑，离开本页也不会变成「拉取分类失败」
                                                    container.selectSiteAsync(site)
                                                    container.awaitSiteSelected()
                                                    snackbar.show("已切换到 ${site.name}")
                                                } finally {
                                                    switchingSiteKey = null
                                                    switchingSiteName = null
                                                }
                                            }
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
                            description = "在上面的输入框粘贴订阅地址，或从本地导入 TVBox 配置 / 猫源 zip",
                                compact = true,
                            )
                        }
                    }
                    } else {
                        item(key = "live-form") {
                            Panel(modifier = Modifier.padding(top = Space.sm)) {
                                Text(
                                    text = "添加直播源",
                                    style = MaterialTheme.typography.titleMedium,
                                    color = CatClaw.colors.textPrimary,
                                )
                                Spacer(Modifier.height(Space.xs))
                                Text(
                                    text = "支持 M3U / M3U8 和 TVBox 直播源地址；添加后会立即切换到这个源。",
                                    style = MaterialTheme.typography.bodySmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                                Spacer(Modifier.height(Space.md))
                                CatClawTextField(
                                    value = liveInput,
                                    onValueChange = {
                                        liveInput = it
                                        liveError = null
                                    },
                                    placeholder = "https://example.com/live.m3u",
                                    leadingIcon = Icons.Default.Settings,
                                    isError = liveError != null,
                                    errorText = liveError,
                                )
                                Spacer(Modifier.height(Space.sm))
                                PrimaryButton(
                                    text = "添加并切换",
                                    onClick = {
                                        val raw = liveInput.trim()
                                        if (!raw.startsWith("http://") && !raw.startsWith("https://")) {
                                            liveError = "请输入 http(s) 开头的直播源地址"
                                        } else {
                                            Prefs.addLiveUrl(context, raw)
                                            Prefs.setLiveActiveUrl(context, raw)
                                            Prefs.setLiveMergeAll(context, false)
                                            liveUrls = Prefs.liveUrls(context)
                                            activeLiveUrl = raw
                                            liveInput = ""
                                            liveError = null
                                            snackbar.show("已添加直播源：${Uri.parse(raw).host ?: raw}")
                                        }
                                    },
                                    enabled = liveInput.isNotBlank(),
                                )
                            }
                        }

                        if (liveUrls.isEmpty()) {
                            item(key = "live-empty") {
                                EmptyState(
                                    icon = Icons.Default.Settings,
                                    title = "还没有直播源",
                                    description = "在上面粘贴 M3U / M3U8 地址，或从订阅里自带直播源同步。",
                                    compact = true,
                                )
                            }
                        } else {
                            item(key = "live-header") {
                                SectionHeader(
                                    title = "已保存的直播源",
                                    subtitle = "共 ${liveUrls.size} 条，点「使用」切换",
                                    modifier = Modifier.padding(top = Space.md),
                                )
                            }
                            items(liveUrls, key = { it }) { url ->
                                LiveSourceConfigRow(
                                    url = url,
                                    active = url == activeLiveUrl,
                                    onUse = {
                                        Prefs.setLiveActiveUrl(context, url)
                                        Prefs.setLiveMergeAll(context, false)
                                        activeLiveUrl = url
                                        snackbar.show("已切换直播源：${Uri.parse(url).host ?: url}")
                                    },
                                    onDelete = {
                                        Prefs.removeLiveUrl(context, url)
                                        val remaining = Prefs.liveUrls(context)
                                        liveUrls = remaining
                                        if (activeLiveUrl == url) {
                                            activeLiveUrl = remaining.firstOrNull()
                                            Prefs.setLiveActiveUrl(context, activeLiveUrl)
                                        }
                                        snackbar.show("已移除直播源")
                                    },
                                )
                            }
                        }
                    }
                }
            }
        }

        if (showLinePicker) {
            LinePickerSheet(
                lines = pendingLines,
                onPick = { index ->
                    showLinePicker = false
                    val url = pendingLineUrl
                    pendingLineUrl = null
                    val name = pendingName
                    val autoFill = pendingAutoFillName
                    pendingName = null
                    pendingAutoFillName = false
                    if (url != null) scope.launch {
                        withSourceLoading(url) { doLoad(url, index, name, autoFill) }
                    }
                },
                onDismiss = {
                    showLinePicker = false
                    pendingLineUrl = null
                    pendingName = null
                    pendingAutoFillName = false
                },
            )
        }

        renameTarget?.let { target ->
            AlertDialog(
                onDismissRequest = { if (!renameBusy) renameTarget = null },
                shape = RoundedCornerShape(Radius.lg),
                containerColor = CatClaw.colors.surface,
                titleContentColor = CatClaw.colors.textPrimary,
                textContentColor = CatClaw.colors.textSecondary,
                title = {
                    Text(text = "编辑订阅名称", style = MaterialTheme.typography.titleMedium)
                },
                text = {
                    Column {
                        CatClawTextField(
                            value = renameInput,
                            onValueChange = {
                                renameInput = it.take(60)
                                renameError = null
                            },
                            placeholder = "订阅名称",
                            leadingIcon = Icons.Default.Edit,
                            enabled = !renameBusy,
                            isError = renameError != null,
                            errorText = renameError,
                        )
                    }
                },
                confirmButton = {
                    PrimaryButton(
                        text = "保存",
                        onClick = {
                            val newName = renameInput.trim()
                            if (newName.isEmpty()) {
                                renameError = "请输入订阅名称"
                            } else {
                                scope.launch {
                                    renameBusy = true
                                    val ok = container.renameSubscription(target.url, newName)
                                    renameBusy = false
                                    if (ok) {
                                        if (autoFilledNameUrl == target.url) {
                                            nameInput = newName.take(60)
                                        }
                                        renameTarget = null
                                        snackbar.show("订阅名称已更新")
                                    } else {
                                        renameError = "保存失败，请重试"
                                    }
                                }
                            }
                        },
                        enabled = renameInput.isNotBlank() && !renameBusy,
                        loading = renameBusy,
                    )
                },
                dismissButton = {
                    GhostButton(
                        text = "取消",
                        onClick = { if (!renameBusy) renameTarget = null },
                        enabled = !renameBusy,
                    )
                },
            )
        }

        deleteTarget?.let { target ->
            CatClawConfirmDialog(
                title = "从历史里移除这条订阅？",
                message = "只移除记录，不会清空已经加载的站点。也可以之后重新加载它。",
                confirmText = "移除",
                destructive = true,
                onConfirm = {
                    deleteTarget = null
                    scope.launch {
                        container.forgetSubscription(target.url)
                        snackbar.show("已从历史移除")
                    }
                },
                onDismiss = { deleteTarget = null },
            )
        }

        pythonDeleteTarget?.let { target ->
            CatClawConfirmDialog(
                title = "移除这个 Python 脚本源？",
                message = "将从独立列表中移除「${target.name}」并清理应用内保存的脚本副本，不影响其它订阅和 Python 脚本。",
                confirmText = "移除",
                destructive = true,
                onConfirm = {
                    pythonDeleteTarget = null
                    scope.launch {
                        container.removePythonSource(target.id)
                        snackbar.show("已移除 Python 源：${target.name}")
                    }
                },
                onDismiss = { pythonDeleteTarget = null },
            )
        }

        if (showPushDialog) {
            PushDialog(container = container, onDismiss = { showPushDialog = false })
        }
        if (showLocalFilePicker) {
            LocalFilePickerSheet(
                onDismiss = { showLocalFilePicker = false },
                onPickFile = { file ->
                    showLocalFilePicker = false
                    importLocalFile(file)
                },
            )
        }
}

/** 源配置页的入口横幅（本地导入 / 扫码推送）：放在表单里而不是藏进设置。 */
@Composable
private fun SourceActionBanner(
    icon: ImageVector,
    title: String,
    subtitle: String,
    trailingDescription: String,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(colors.surfaceElevated)
            .border(1.dp, colors.hairline, CatClawShape.card)
            .focusRing(CatClawShape.card, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(horizontal = Space.md, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(36.dp)
                .clip(RoundedCornerShape(Radius.sm))
                .background(colors.brandSoft),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                icon,
                contentDescription = null,
                tint = colors.brand,
                modifier = Modifier.size(19.dp),
            )
        }
        Spacer(Modifier.width(Space.sm))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyMedium,
                color = colors.textPrimary,
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
            )
        }
        Icon(
            Icons.Default.ChevronRight,
            contentDescription = trailingDescription,
            tint = colors.textTertiary,
            modifier = Modifier.size(18.dp),
        )
    }
}

private enum class SourceKindTab { Vod, Live }

@Composable
private fun LiveSourceConfigRow(
    url: String,
    active: Boolean,
    onUse: () -> Unit,
    onDelete: () -> Unit,
) {
    val colors = CatClaw.colors
    val host = Uri.parse(url).host ?: url
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(if (active) colors.brandSoft else colors.surfaceElevated)
            .border(
                1.dp,
                if (active) colors.brand.copy(alpha = 0.55f) else colors.hairline,
                CatClawShape.card,
            )
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = host,
                style = MaterialTheme.typography.bodyMedium,
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = url,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (active) {
            Text(
                text = "使用中",
                style = MaterialTheme.typography.labelSmall,
                color = colors.brand,
            )
        } else {
            GhostButton(text = "使用", onClick = onUse)
        }
        IconButton(onClick = onDelete) {
            Icon(
                Icons.Default.DeleteOutline,
                contentDescription = "移除直播源",
                tint = colors.textTertiary,
            )
        }
    }
}

/** 独立列表里的一行 Python 脚本源：名称 + 文件名 + 启用开关 + 删除。 */
@Composable
private fun PythonSourceRow(
    source: PythonSource,
    onToggle: () -> Unit,
    onDelete: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(if (source.enabled) colors.brandSoft else colors.surface)
            .border(
                1.dp,
                if (source.enabled) colors.brand.copy(alpha = 0.45f) else colors.hairline,
                CatClawShape.card,
            )
            .padding(start = Space.md, top = 6.dp, bottom = 6.dp, end = Space.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = source.name,
                style = MaterialTheme.typography.bodyMedium.copy(lineHeight = 18.sp),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = "${source.fileName} · ${if (source.enabled) "已并入站点列表" else "未启用"}",
                style = MaterialTheme.typography.labelSmall.copy(lineHeight = 13.sp),
                color = if (source.enabled) colors.brand else colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        CatClawChip(
            text = if (source.enabled) "已启用" else "启用",
            selected = source.enabled,
            onClick = onToggle,
        )
        IconButton(onClick = onDelete) {
            Icon(
                Icons.Default.DeleteOutline,
                contentDescription = "移除 Python 源",
                tint = colors.textTertiary,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

@Composable
private fun SiteRow(
    site: VodSite,
    selected: Boolean,
    switching: Boolean = false,
    enabled: Boolean = true,
    onClick: () -> Unit,
) {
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
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = Space.md, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = site.name,
                    style = MaterialTheme.typography.bodyMedium.copy(lineHeight = 18.sp),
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
            Spacer(Modifier.height(1.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                StatusDot(
                    text = if (usable) typeLabel(site) else (site.statusNote ?: "不可用"),
                    color = if (usable) colors.textTertiary else colors.warning,
                )
            }
        }
        if (usable) {
            CatClawChip(
                text = when {
                    switching -> "切换中"
                    selected -> "使用中"
                    else -> "切换"
                },
                selected = selected && !switching,
                onClick = onClick,
                loading = switching,
                enabled = enabled && !switching,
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

/** 已保存订阅的一行：名称 + 主机（多仓时标出线路）+ 使用/删除。 */
@Composable
private fun SavedSubscriptionRow(
    row: VideoDatabase.SubscriptionRow,
    current: Boolean,
    loading: Boolean,
    enabled: Boolean,
    onUse: () -> Unit,
    onEdit: () -> Unit,
    onDelete: () -> Unit,
) {
    val colors = CatClaw.colors
    val ref = SubscriptionRef.parse(row.url)
    val host = when {
        LocalCatBundleStore.isUrl(row.url) -> "本地猫源"
        LocalSubscriptionStore.isLocalUrl(row.url) -> "本地文件"
        else -> ref.url.substringAfter("://").substringBefore("/").ifBlank { ref.url }
    }
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(colors.surface)
            .border(
                1.dp,
                if (current) colors.hairlineStrong else colors.hairline,
                CatClawShape.card,
            )
            .padding(start = Space.md, top = Space.sm, bottom = Space.sm, end = Space.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = row.name.ifBlank { host },
                style = MaterialTheme.typography.bodyMedium,
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = buildString {
                    append(host)
                    if (ref.lineIndex > 0) append(" · 线路 ${ref.lineIndex + 1}")
                },
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (loading) {
            CatClawChip(
                text = "切换中",
                selected = false,
                onClick = onUse,
                loading = true,
                enabled = false,
                modifier = Modifier.padding(horizontal = Space.sm),
            )
        } else if (current) {
            StatusDot(
                text = "使用中",
                color = colors.brand,
                modifier = Modifier.padding(horizontal = Space.sm),
            )
        } else {
            CatClawChip(
                text = "使用",
                selected = false,
                onClick = onUse,
                enabled = enabled,
            )
        }
        IconButton(onClick = onEdit, enabled = enabled) {
            Icon(
                Icons.Default.Edit,
                contentDescription = "编辑名称",
                tint = colors.textTertiary,
                modifier = Modifier.size(17.dp),
            )
        }
        IconButton(onClick = onDelete, enabled = enabled) {
            Icon(
                Icons.Default.DeleteOutline,
                contentDescription = "移除",
                tint = colors.textTertiary,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}
