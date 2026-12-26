package com.catclaw.video.ui

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.BugReport
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import com.catclaw.video.data.diagnostic.AppLog
import com.catclaw.video.data.diagnostic.CrashReporter
import com.catclaw.video.data.diagnostic.DiagnosticLogRules
import com.catclaw.video.data.diagnostic.DiagnosticLogStore
import com.catclaw.video.data.diagnostic.LogEntry
import com.catclaw.video.data.diagnostic.LogLevel
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawConfirmDialog
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.RoundIconButton
import com.catclaw.video.ui.components.SearchField
import com.catclaw.video.ui.components.SecondaryButton
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 诊断日志页（页面结构移植自猫爪音乐 `DiagnosticLogScreen`）。
 *
 * <p>每次进页/点刷新都现读文件：日志是别的协程在写的，缓存会看到一份旧文件，
 * 而「我复现了却没记上」正是这类页面最容易被误判成坏了的地方。</p>
 */
@Composable
fun DiagnosticLogScreen(onBack: () -> Unit) {
    val context = LocalContext.current
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()
    val store = remember { DiagnosticLogStore.get(context) }
    val crashReporter = remember { CrashReporter.get(context) }

    var tick by remember { mutableIntStateOf(0) }
    var showCrash by remember { mutableStateOf(false) }
    var enabled by remember { mutableStateOf(store.enabled) }
    var level by remember { mutableStateOf<LogLevel?>(null) }
    var tag by remember { mutableStateOf<String?>(null) }
    var query by remember { mutableStateOf("") }
    var copied by remember { mutableIntStateOf(0) }
    var exporting by remember { mutableStateOf(false) }
    fun saveLogsNow() {
        if (exporting) return
        scope.launch {
            exporting = true
            store.savePackageToDownloads()
                .onSuccess { path -> snackbar.show("诊断包已保存：$path") }
                .onFailure { snackbar.show("保存失败：${it.message ?: it.javaClass.simpleName}") }
            exporting = false
        }
    }
    val writePermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (granted) {
            saveLogsNow()
        } else {
            snackbar.show("没有写入存储权限，无法保存到下载目录")
        }
    }
    var confirmClear by remember { mutableStateOf(false) }

    // 刚复制了几条：给一句会自己消失的回执，否则点完没有任何反馈
    LaunchedEffect(copied) {
        if (copied > 0) {
            delay(1800)
            copied = 0
        }
    }

    // 只有 tick 变化才重读文件：level/tag/query 都是在内存里筛
    val all by produceState<List<LogEntry>>(initialValue = emptyList(), tick) {
        value = store.entries()
    }
    // 崩溃栈单独一个文件：启动闪退时用户能直接把这段发给开发者
    val crashText by produceState(initialValue = "", tick) {
        value = withContext(Dispatchers.IO) { crashReporter.readText() }
    }
    val entries = remember(all, level, tag, query) {
        DiagnosticLogRules.filter(all, level = level, tag = tag, query = query)
    }
    val tags = remember(all) { DiagnosticLogRules.tagsOf(all).take(6) }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "诊断日志",
                subtitle = "DEBUG LOG",
                onBack = onBack,
                actions = {
                    RoundIconButton(
                        icon = Icons.Default.Refresh,
                        contentDescription = "刷新",
                        onClick = { tick += 1 },
                    )
                },
            )
        },
    ) {
        Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            Column(
                modifier = Modifier
                    .widthIn(max = 900.dp)
                    .fillMaxSize()
                    .padding(horizontal = Space.screenH),
            ) {
                Spacer(Modifier.height(Space.sm))

                // 开关：与设置页同一个 Prefs 键，关掉后仍打 logcat 与内存环形缓冲
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(Radius.md))
                        .background(CatClaw.colors.surface)
                        .border(1.dp, CatClaw.colors.hairline, RoundedCornerShape(Radius.md))
                        .padding(horizontal = Space.md, vertical = Space.sm),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "记录诊断日志",
                            style = MaterialTheme.typography.bodyMedium,
                            color = CatClaw.colors.textPrimary,
                        )
                        Text(
                            text = "DEBUG 级别，写入应用专属目录（无需存储权限）；关闭后只打 logcat",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.textTertiary,
                        )
                    }
                    Switch(
                        checked = enabled,
                        onCheckedChange = { on ->
                            enabled = on
                            store.enabled = on
                            scope.launch {
                                if (on) {
                                    // 先把内存里的启动日志补写进文件，再记一条开启标记：
                                    // 刚开启就能看到内容，也证明目录确实可写（不需要存储权限）
                                    store.seedRecent(AppLog.recentLines())
                                    AppLog.i("Diagnostic", "诊断日志已开启 · ${store.path()}")
                                }
                                tick += 1
                            }
                        },
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = CatClaw.colors.onBrand,
                            checkedTrackColor = CatClaw.colors.brand,
                            uncheckedThumbColor = CatClaw.colors.textTertiary,
                            uncheckedTrackColor = CatClaw.colors.surfaceElevated,
                            uncheckedBorderColor = CatClaw.colors.hairline,
                        ),
                    )
                }

                if (crashText.isNotBlank()) {
                    Spacer(Modifier.height(Space.sm))
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(Radius.md))
                            .background(CatClaw.colors.danger.copy(alpha = 0.10f))
                            .border(
                                1.dp,
                                CatClaw.colors.danger.copy(alpha = 0.35f),
                                RoundedCornerShape(Radius.md),
                            )
                            .padding(start = Space.md, top = Space.xs, bottom = Space.xs),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "最近一次崩溃记录",
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = crashText.lineSequence().firstOrNull { it.isNotBlank() }
                                    ?.take(60) ?: "",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textTertiary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        TextButton(onClick = { showCrash = true }) {
                            Text("查看", color = CatClaw.colors.brand)
                        }
                    }
                }
                Spacer(Modifier.height(Space.sm))

                // 级别筛选
                Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                    CatClawChip(
                        text = "全部",
                        selected = level == null,
                        onClick = { level = null },
                    )
                    LogLevel.entries.forEach { item ->
                        CatClawChip(
                            text = item.code,
                            selected = level == item,
                            onClick = { level = if (level == item) null else item },
                        )
                    }
                }

                // 标签筛选：按出现次数取前几个，窄屏横向滚动
                if (tags.isNotEmpty()) {
                    Spacer(Modifier.height(Space.sm))
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(Space.sm),
                    ) {
                        tags.forEach { name ->
                            CatClawChip(
                                text = name,
                                selected = tag == name,
                                onClick = { tag = if (tag == name) null else name },
                            )
                        }
                    }
                }

                Spacer(Modifier.height(Space.sm))
                SearchField(
                    value = query,
                    onValueChange = { query = it },
                    onSearch = {},
                    placeholder = "搜索日志内容或标签",
                )

                Spacer(Modifier.height(Space.sm))
                Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                    SecondaryButton(
                        text = "清空",
                        onClick = { confirmClear = true },
                        height = Sizes.buttonSmall,
                        modifier = Modifier.weight(1f),
                    )
                    SecondaryButton(
                                text = if (exporting) "保存中…" else "保存到本地",
                                onClick = {
                            if (!exporting) {
                                val needsPermission = Build.VERSION.SDK_INT <= Build.VERSION_CODES.P &&
                                    ContextCompat.checkSelfPermission(
                                        context,
                                        Manifest.permission.WRITE_EXTERNAL_STORAGE,
                                    ) != PackageManager.PERMISSION_GRANTED
                                if (needsPermission) {
                                    writePermissionLauncher.launch(
                                        Manifest.permission.WRITE_EXTERNAL_STORAGE,
                                    )
                                } else {
                                    saveLogsNow()
                                }
                            }
                        },
                        enabled = !exporting,
                        height = Sizes.buttonSmall,
                        modifier = Modifier.weight(1f),
                    )
                    // 复制屏幕上这几条（跟随级别/标签/关键词筛过的），与看到的保持一致
                    SecondaryButton(
                        text = "复制",
                        onClick = {
                            val text = entries.joinToString("\n") {
                                DiagnosticLogRules.format(it.timestamp, it.level, it.tag, it.message)
                            }
                            val clipboard =
                                context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                            clipboard.setPrimaryClip(ClipData.newPlainText("catclaw-log", text))
                            copied = entries.size
                        },
                        enabled = entries.isNotEmpty(),
                        height = Sizes.buttonSmall,
                        modifier = Modifier.weight(1f),
                    )
                }
                if (copied > 0) {
                    Text(
                        text = "已复制 $copied 条日志",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                        modifier = Modifier.padding(top = Space.xs),
                    )
                }

                Spacer(Modifier.height(Space.sm))

                if (entries.isEmpty()) {
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .fillMaxWidth(),
                        contentAlignment = Alignment.Center,
                    ) {
                        EmptyState(
                            icon = Icons.Default.BugReport,
                            title = when {
                                query.isNotBlank() -> "没有匹配的日志"
                                !enabled -> "诊断日志未开启"
                                else -> "还没有日志"
                            },
                            description = when {
                                query.isNotBlank() -> "换个关键词，或清空搜索条件"
                                !enabled -> "打开上面的开关，复现问题后回来看记录"
                                else -> "正常使用应用后，这里会出现 DEBUG 级别的日志"
                            },
                        )
                    }
                } else {
                    LazyColumn(
                        modifier = Modifier.weight(1f),
                        verticalArrangement = Arrangement.spacedBy(Space.sm),
                    ) {
                        items(entries) { entry ->
                            LogRow(entry)
                        }
                    }
                }

                Text(
                    text = store.path(),
                    style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                    color = CatClaw.colors.textTertiary,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(vertical = Space.sm),
                )
            }
        }
    }

    if (showCrash) {
        AlertDialog(
            onDismissRequest = { showCrash = false },
            title = { Text("崩溃记录") },
            text = {
                Box(
                    modifier = Modifier
                        .heightIn(max = 360.dp)
                        .verticalScroll(rememberScrollState()),
                ) {
                    Text(
                        text = crashText,
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                        ),
                        color = CatClaw.colors.textSecondary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    val clipboard =
                        context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    clipboard.setPrimaryClip(ClipData.newPlainText("catclaw-crash", crashText))
                    showCrash = false
                    snackbar.show("崩溃记录已复制")
                }) {
                    Text("复制")
                }
            },
            dismissButton = {
                TextButton(onClick = { showCrash = false }) {
                    Text("关闭")
                }
            },
        )
    }

    if (confirmClear) {
        CatClawConfirmDialog(
            title = "清空诊断日志？",
            message = "只删除 diagnostic/debug.log，不影响订阅、收藏与观看记录。",
            confirmText = "清空",
            destructive = true,
            onConfirm = {
                confirmClear = false
                scope.launch {
                    store.clear()
                    tick += 1
                    snackbar.show("诊断日志已清空")
                }
            },
            onDismiss = { confirmClear = false },
        )
    }
}

@Composable
private fun LogRow(entry: LogEntry) {
    val colors = CatClaw.colors
    val tint = when (entry.level) {
        LogLevel.Debug -> colors.textTertiary
        LogLevel.Info -> colors.textSecondary
        LogLevel.Warn -> Color(0xFFE6A23C)
        LogLevel.Error -> colors.danger
    }
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(Radius.sm))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(Radius.sm))
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.Top,
    ) {
        // 级别用字母方块而不是纯颜色：深浅主题下都能看清
        Box(
            modifier = Modifier
                .size(20.dp)
                .clip(RoundedCornerShape(Radius.xs))
                .background(tint.copy(alpha = 0.16f)),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text = entry.level.code,
                style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                color = tint,
            )
        }
        Spacer(Modifier.width(Space.sm))
        Text(
            text = entry.timestamp,
            style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
            color = colors.textTertiary,
        )
        Spacer(Modifier.width(Space.sm))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = entry.tag,
                style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.SemiBold),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = entry.message,
                style = MaterialTheme.typography.bodySmall,
                color = colors.textSecondary,
                maxLines = 4,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}
