package com.catclaw.video.ui.components

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import java.io.File
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 单个目录最多列出的条目数。
 *
 * <p>系统根目录、`/storage` 这类目录动辄上千项，全量渲染会让遥控器焦点移动明显掉帧；
 * 300 项足够找文件，超出时在列表上方提示「仅显示前 N 项」。</p>
 */
private const val PICKER_MAX_ENTRIES = 300

/** 文件选择器里的一行：目录只用来进入，文件才是可选目标。 */
private data class LocalPickerEntry(
    val file: File,
    val isDirectory: Boolean,
    val sizeBytes: Long,
)

/** 一次目录读取的结果；[truncated] 表示命中 [PICKER_MAX_ENTRIES] 上限。 */
private data class LocalDirListing(
    val entries: List<LocalPickerEntry>,
    val truncated: Boolean,
)

/**
 * 当前是否已拿到「浏览真实路径」的权限。
 *
 * <ul>
 *   <li>Android 11+：`MANAGE_EXTERNAL_STORAGE`（所有文件访问），用
 *       [Environment.isExternalStorageManager] 判断；</li>
 *   <li>Android 6~10：`READ_EXTERNAL_STORAGE` 运行时权限。</li>
 * </ul>
 *
 * <p>全部 runCatching：某些定制固件在权限检查时也会抛 SecurityException，这里只降级成
 * 「未授权」，绝不把异常抛给 Compose。</p>
 */
private fun storagePermissionGranted(context: Context): Boolean = runCatching {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        Environment.isExternalStorageManager()
    } else {
        ContextCompat.checkSelfPermission(
            context,
            Manifest.permission.READ_EXTERNAL_STORAGE,
        ) == PackageManager.PERMISSION_GRANTED
    }
}.getOrDefault(false)

/** 文件浏览起点：共享存储根目录；极端固件上取不到时退到 `/`，不让整个弹层打不开。 */
private fun storageRoot(): File = runCatching {
    val external = Environment.getExternalStorageDirectory()
    if (external != null && external.isDirectory) external else File("/")
}.getOrElse { File("/") }

/**
 * 读一个目录：隐藏点文件、目录在前、名称升序、文件带字节数。
 *
 * <p>`listFiles()` 在无权限/目录被删时会返回 null，这里转成可读的中文异常，
 * 由 UI 层展示在弹层内。</p>
 */
private fun readDirectory(directory: File): LocalDirListing {
    val children = directory.listFiles()
        ?: throw IllegalStateException("无法读取该目录，可能没有文件访问权限")

    val directories = ArrayList<LocalPickerEntry>()
    val files = ArrayList<LocalPickerEntry>()
    for (child in children) {
        val name = child.name ?: continue
        if (name.startsWith(".")) continue
        val isDirectory = runCatching { child.isDirectory }.getOrDefault(false)
        val isFile = !isDirectory && runCatching { child.isFile }.getOrDefault(false)
        if (!isDirectory && !isFile) continue
        val size = if (isFile) runCatching { child.length() }.getOrDefault(0L) else 0L
        val entry = LocalPickerEntry(file = child, isDirectory = isDirectory, sizeBytes = size)
        if (isDirectory) directories.add(entry) else files.add(entry)
    }
    directories.sortBy { it.file.name.lowercase(Locale.ROOT) }
    files.sortBy { it.file.name.lowercase(Locale.ROOT) }

    val merged = ArrayList<LocalPickerEntry>(directories.size + files.size)
    merged.addAll(directories)
    merged.addAll(files)
    return LocalDirListing(
        entries = merged.take(PICKER_MAX_ENTRIES),
        truncated = merged.size > PICKER_MAX_ENTRIES,
    )
}

/** 文件大小：小于 1 MB 显示 KB，其余显示 MB。 */
private fun formatFileSize(bytes: Long): String {
    if (bytes <= 0L) return "0 KB"
    val kb = bytes / 1024.0
    return if (kb < 1024.0) {
        val text = if (kb < 10.0) String.format(Locale.US, "%.1f", kb) else kb.toLong().toString()
        "$text KB"
    } else {
        String.format(Locale.US, "%.1f MB", kb / 1024.0)
    }
}

/**
 * 自研本地文件选择器（源配置页导入本地订阅 / 猫源 zip 用）。
 *
 * <p>为什么不用系统 SAF：部分电视固件的 DocumentsUI 一点就闪退，而这里只需要「从真实路径
 * 挑一个文件」，用应用内弹层可以让遥控器焦点、错误提示、权限流程全部可控。</p>
 *
 * <p>交互：从共享存储根目录开始浏览，目录在前、文件在后；点目录进入、点文件立即
 * [onPickFile]（由调用方负责关闭本弹层）。列表 / 上一级 / 授权按钮都可用遥控器聚焦，
 * 初始焦点落在首选行，列表行获得焦点时会自动滚入视野。</p>
 *
 * @param onDismiss 关闭弹层（遮罩点击、返回键、关闭按钮）。
 * @param onPickFile 选中一个文件回调；调用方拿到 File 后自行导入并关闭弹层。
 */
@Composable
fun LocalFilePickerSheet(
    onDismiss: () -> Unit,
    onPickFile: (java.io.File) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val needsAllFilesAccess = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R

    var granted by remember { mutableStateOf(storagePermissionGranted(context)) }
    var loading by remember { mutableStateOf(granted) }
    var error by remember { mutableStateOf<String?>(null) }
    var currentDir by remember { mutableStateOf(storageRoot()) }
    var entries by remember { mutableStateOf<List<LocalPickerEntry>>(emptyList()) }
    var truncated by remember { mutableStateOf(false) }
    var reloadSignal by remember { mutableIntStateOf(0) }

    val canGoUp = remember(currentDir) {
        runCatching { currentDir.parentFile != null }.getOrDefault(false)
    }

    // Android 6~10：运行时读存储权限。Android 11+ 不用这个 launcher（走系统设置页）。
    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { ok ->
        granted = ok || storagePermissionGranted(context)
        if (!granted) error = "未授予存储权限，无法浏览本地文件"
    }

    // 从系统设置页返回时重新检查（Android 11+ 的「所有文件访问」没有回调，只能靠 ON_RESUME）。
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        val now = storagePermissionGranted(context)
        if (now != granted) {
            granted = now
            if (now) error = null
        }
    }

    // 目录读取放 IO 线程；所有异常只落到 error 状态，弹层内提示，不抛到 Composable。
    LaunchedEffect(currentDir, granted, reloadSignal) {
        if (!granted) {
            entries = emptyList()
            truncated = false
            loading = false
            return@LaunchedEffect
        }
        loading = true
        val result = withContext(Dispatchers.IO) { runCatching { readDirectory(currentDir) } }
        result
            .onSuccess {
                entries = it.entries
                truncated = it.truncated
                error = null
            }
            .onFailure {
                entries = emptyList()
                truncated = false
                error = it.message ?: it.javaClass.simpleName
            }
        loading = false
    }

    val grantFocus = remember { FocusRequester() }
    val upFocus = remember { FocusRequester() }
    val retryFocus = remember { FocusRequester() }
    val rowFocuses = remember(entries) { List(entries.size) { FocusRequester() } }
    val listState = rememberLazyListState()
    var focusedIndex by remember { mutableIntStateOf(-1) }
    val moveJob = remember { mutableStateOf<Job?>(null) }

    fun navigateTo(target: File) {
        if (runCatching { target.absolutePath == currentDir.absolutePath }.getOrDefault(true)) return
        moveJob.value?.cancel()
        loading = true
        entries = emptyList()
        truncated = false
        error = null
        focusedIndex = -1
        currentDir = target
    }

    /**
     * 在当前目录内按行移动焦点。
     *
     * <p>LazyColumn 只组合可见项，**默认焦点搜索找不到屏幕外的行**，遥控器会「卡在最后一
     * 个可见行」。这里手动算目标行：已可见直接 requestFocus（配合 bringIntoView 少滚动），
     * 不可见先按行滚动一屏让目标进入组合，再 requestFocus；失败再退化为把目标滚到首行。
     * 返回 true 表示本事件已消费，避免默认焦点搜索又把焦点甩到别处。</p>
     */
    fun moveRowFocus(delta: Int): Boolean {
        val from = focusedIndex
        if (from !in entries.indices) return false
        val target = from + delta
        if (target !in entries.indices) return false
        // 先乐观更新下标：遥控器长按会连续触发 KeyDown，若等 requestFocus 回调再更新，
        // 连续事件会重复算同一目标行，表现为「按住下键没反应」。
        focusedIndex = target
        moveJob.value?.cancel()
        moveJob.value = scope.launch {
            val visible = listState.layoutInfo.visibleItemsInfo
            val first = visible.firstOrNull()?.index ?: 0
            val last = visible.lastOrNull()?.index ?: first
            if (target !in first..last) {
                val scrollTarget = if (target > last) first + (target - last) else target
                runCatching { listState.scrollToItem(scrollTarget.coerceAtLeast(0)) }
                delay(30)
            }
            if (runCatching { rowFocuses[target].requestFocus() }.isFailure) {
                runCatching { listState.scrollToItem(target) }
                delay(30)
                runCatching { rowFocuses[target].requestFocus() }
            }
        }
        return true
    }

    // 读取失败时给一个可聚焦的「重新读取」；没有上一级可退时也显示它，保证焦点不会丢。
    val showRetry = !loading && entries.isEmpty() && (error != null || !canGoUp)
    val preferredFocus = when {
        !granted -> grantFocus
        entries.isNotEmpty() -> rowFocuses.first()
        canGoUp -> upFocus
        else -> retryFocus
    }

    // CatClawSheet 打开时只请求一次初始焦点；目录是异步读的，这里等列表落位后把焦点
    // 补落到首选行，避免「弹层打开了但遥控器怎么按都没反应」。
    LaunchedEffect(granted, currentDir, entries, canGoUp) {
        repeat(3) {
            delay(60)
            if (runCatching { preferredFocus.requestFocus() }.isSuccess) return@LaunchedEffect
        }
    }

    CatClawSheet(onDismiss = onDismiss, contentFocus = preferredFocus) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .fillMaxHeight(0.82f)
                .padding(horizontal = Space.screenH),
        ) {
            Column(modifier = Modifier.fillMaxWidth()) {
                Text(
                    text = "选择本地文件",
                    style = MaterialTheme.typography.titleMedium,
                    color = CatClaw.colors.textPrimary,
                )
                Text(
                    text = currentDir.absolutePath,
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.height(Space.sm))

            if (!granted) {
                PermissionPanel(
                    needsAllFilesAccess = needsAllFilesAccess,
                    error = error,
                    grantFocus = grantFocus,
                    onGrant = {
                        if (needsAllFilesAccess) {
                            val appSettings = Intent(
                                Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                            ).apply {
                                data = Uri.parse("package:${context.packageName}")
                            }
                            val opened =
                                runCatching { context.startActivity(appSettings) }.isSuccess ||
                                    runCatching {
                                        context.startActivity(
                                            Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION),
                                        )
                                    }.isSuccess
                            if (!opened) {
                                error = "无法打开系统「所有文件访问」设置页，请到系统设置里手动授权"
                            }
                        } else {
                            runCatching {
                                permissionLauncher.launch(Manifest.permission.READ_EXTERNAL_STORAGE)
                            }.onFailure {
                                error = "无法请求存储权限：${it.message ?: it.javaClass.simpleName}"
                            }
                        }
                    },
                )
            } else {
                if (canGoUp) {
                    UpLevelRow(
                        focusRequester = upFocus,
                        onClick = {
                            runCatching { currentDir.parentFile }.getOrNull()?.let { navigateTo(it) }
                        },
                    )
                    Spacer(Modifier.height(Space.xs))
                }
                if (truncated) {
                    Text(
                        text = "目录内容较多，仅显示前 $PICKER_MAX_ENTRIES 项",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                        modifier = Modifier.padding(horizontal = Space.md, vertical = Space.xxs),
                    )
                }

                val listingError = error
                Box(modifier = Modifier.fillMaxWidth().weight(1f)) {
                    when {
                        loading -> PickerHint("正在读取目录…")
                        listingError != null -> Column {
                            PickerHint(listingError, CatClaw.colors.danger)
                            if (showRetry) {
                                RetryRow(
                                    focusRequester = retryFocus,
                                    onClick = {
                                        error = null
                                        loading = true
                                        reloadSignal++
                                    },
                                )
                            }
                        }
                        entries.isEmpty() -> Column {
                            PickerHint("这个目录是空的")
                            if (showRetry) {
                                RetryRow(
                                    focusRequester = retryFocus,
                                    onClick = {
                                        error = null
                                        loading = true
                                        reloadSignal++
                                    },
                                )
                            }
                        }
                        else -> LazyColumn(
                            state = listState,
                            modifier = Modifier
                                .fillMaxSize()
                                .onPreviewKeyEvent { event ->
                                    if (event.type == KeyEventType.KeyDown) {
                                        when (event.key) {
                                            Key.DirectionDown -> moveRowFocus(1)
                                            Key.DirectionUp -> moveRowFocus(-1)
                                            else -> false
                                        }
                                    } else {
                                        false
                                    }
                                },
                            contentPadding = PaddingValues(bottom = Space.md),
                            verticalArrangement = Arrangement.spacedBy(Space.xxs),
                        ) {
                            itemsIndexed(entries, key = { _, entry -> entry.file.absolutePath }) { index, entry ->
                                LocalPickerRow(
                                    entry = entry,
                                    rowFocus = rowFocuses[index],
                                    onFocused = { focusedIndex = index },
                                    onClick = {
                                        if (entry.isDirectory) {
                                            navigateTo(entry.file)
                                        } else {
                                            onPickFile(entry.file)
                                        }
                                    },
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

/** 文件列表的一行：目录进入、文件回调；获得焦点时用 [BringIntoViewRequester] 滚入视野。 */
@Composable
private fun LocalPickerRow(
    entry: LocalPickerEntry,
    rowFocus: FocusRequester,
    onFocused: () -> Unit,
    onClick: () -> Unit,
) {
    val bringIntoView = remember { BringIntoViewRequester() }
    val scope = rememberCoroutineScope()
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 44.dp)
            .clip(CatClawShape.card)
            .focusRing(CatClawShape.card, scaleOnFocus = false)
            .bringIntoViewRequester(bringIntoView)
            .onFocusChanged { state ->
                if (state.isFocused) {
                    onFocused()
                    scope.launch { runCatching { bringIntoView.bringIntoView() } }
                }
            }
            .focusRequester(rowFocus)
            .clickable(onClick = onClick)
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Space.sm),
    ) {
        Box(
            modifier = Modifier
                .size(30.dp)
                .clip(RoundedCornerShape(Radius.xs))
                .background(CatClaw.colors.surfaceElevated),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = if (entry.isDirectory) Icons.Default.Folder else Icons.Default.Description,
                contentDescription = null,
                tint = if (entry.isDirectory) CatClaw.colors.brandSecondary else CatClaw.colors.textTertiary,
                modifier = Modifier.size(18.dp),
            )
        }
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = entry.file.name,
                style = MaterialTheme.typography.bodyMedium,
                color = CatClaw.colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (!entry.isDirectory) {
                Text(
                    text = formatFileSize(entry.sizeBytes),
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                )
            }
        }
        if (entry.isDirectory) {
            Text(
                text = "›",
                style = MaterialTheme.typography.titleMedium,
                color = CatClaw.colors.textTertiary,
            )
        }
    }
}

/** 「上一级」行；和列表行一样可聚焦，遥控器从第一行按上就能到这里（默认焦点搜索）。 */
@Composable
private fun UpLevelRow(
    focusRequester: FocusRequester,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 44.dp)
            .clip(CatClawShape.card)
            .focusRing(CatClawShape.card, scaleOnFocus = false)
            .focusRequester(focusRequester)
            .clickable(onClick = onClick)
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Space.sm),
    ) {
        Text(
            text = "↑",
            style = MaterialTheme.typography.bodyMedium,
            color = CatClaw.colors.textSecondary,
        )
        Text(
            text = "上一级",
            style = MaterialTheme.typography.bodyMedium,
            color = CatClaw.colors.textPrimary,
        )
    }
}

/** 读取失败/根目录为空时的「重新读取」行，保证总有可聚焦项，焦点不会丢。 */
@Composable
private fun RetryRow(
    focusRequester: FocusRequester,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 44.dp)
            .clip(CatClawShape.card)
            .focusRing(CatClawShape.card, scaleOnFocus = false)
            .focusRequester(focusRequester)
            .clickable(onClick = onClick)
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Space.sm),
    ) {
        Icon(
            imageVector = Icons.Default.Refresh,
            contentDescription = null,
            tint = CatClaw.colors.textSecondary,
            modifier = Modifier.size(18.dp),
        )
        Text(
            text = "重新读取",
            style = MaterialTheme.typography.bodyMedium,
            color = CatClaw.colors.textPrimary,
        )
    }
}

/** 未授权时的说明 + 授权按钮；按钮是首选焦点，遥控器按确定就能去系统设置授权。 */
@Composable
private fun PermissionPanel(
    needsAllFilesAccess: Boolean,
    error: String?,
    grantFocus: FocusRequester,
    onGrant: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = Space.md),
        verticalArrangement = Arrangement.spacedBy(Space.sm),
    ) {
        Text(
            text = if (needsAllFilesAccess) {
                "部分电视固件的系统文件选择器会闪退，这里改用应用内浏览。" +
                    "Android 11 及以上需要「所有文件访问」权限才能读取本地目录。"
            } else {
                "部分电视固件的系统文件选择器会闪退，这里改用应用内浏览。" +
                    "需要存储读取权限才能浏览本地目录。"
            },
            style = MaterialTheme.typography.bodySmall,
            color = CatClaw.colors.textSecondary,
        )
        if (error != null) {
            Text(
                text = error,
                style = MaterialTheme.typography.labelSmall,
                color = CatClaw.colors.danger,
            )
        }
        PrimaryButton(
            text = "授予文件访问权限",
            onClick = onGrant,
            modifier = Modifier.focusRequester(grantFocus),
        )
        Text(
            text = "授权后返回本页会自动刷新。",
            style = MaterialTheme.typography.labelSmall,
            color = CatClaw.colors.textTertiary,
        )
    }
}

/** 列表占位提示（读取中 / 空目录 / 错误）。 */
@Composable
private fun PickerHint(
    text: String,
    color: Color = CatClaw.colors.textTertiary,
) {
    Text(
        text = text,
        style = MaterialTheme.typography.bodySmall,
        color = color,
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = Space.md, vertical = Space.md),
    )
}
