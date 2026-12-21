package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.catclaw.video.BuildConfig
import com.catclaw.video.data.update.AppUpdateInfo
import com.catclaw.video.data.update.AppUpdateProgress
import com.catclaw.video.data.update.AppUpdater
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import java.io.File

/**
 * 设置页「检查更新」的状态机。
 *
 * <p>真实请求 GitHub Release → 有新版本弹更新说明 → 按需下载 APK（镜像回退、进度/速度可见、
 * 大小与 SHA-256 校验）→ 调起系统安装器。失败不会假装成功，也不会丢在 Snackbar 里一闪而过：
 * 行内文案保留结论，弹窗给出重试和打开发布页的退路。</p>
 */
@Stable
class AppUpdateCenter internal constructor(
    private val context: android.content.Context,
    private val scope: CoroutineScope,
    private val snackbar: CatClawSnackbarState,
    val currentVersion: String,
) {
    var checking by mutableStateOf(false)
        private set
    var info by mutableStateOf<AppUpdateInfo?>(null)
        private set
    var dialogVisible by mutableStateOf(false)
        private set
    var error by mutableStateOf<String?>(null)
        private set
    var progress by mutableStateOf<AppUpdateProgress?>(null)
        private set
    var downloading by mutableStateOf(false)
        private set
    var downloadedFile by mutableStateOf<File?>(null)
        private set

    private var downloadJob: Job? = null
    private var generation = 0

    val hasUpdate: Boolean
        get() = info?.isNewerThan(currentVersion) == true

    val rowValue: String
        get() = when {
            checking -> "检查中"
            downloading -> progress?.takeIf { it.total > 0 }?.let { "${it.percent}%" } ?: "下载中"
            downloadedFile != null -> "安装"
            error != null && downloadedFile == null -> "重试"
            hasUpdate -> "v${info?.latestVersion}"
            else -> "v$currentVersion"
        }

    val rowDescription: String
        get() {
            val currentError = error
            val ready = downloadedFile != null
            return when {
                checking -> "正在检查 GitHub 最新版本…"
                downloading -> progress?.let {
                    val speed = AppUpdater.formatSpeed(it.bytesPerSecond)
                    "正在下载更新 ${if (it.total > 0) "${it.percent}%" else "…"}" +
                        (if (speed.isNotEmpty()) " · $speed" else "") +
                        (if (it.source.isNotBlank()) " · ${it.source}" else "")
                } ?: "正在连接更新源…"
                ready -> "更新包已下载并通过校验 · 点击安装 v${info?.latestVersion}"
                currentError != null && info == null -> currentError
                hasUpdate -> if (currentError != null) "更新 v${info?.latestVersion} 遇到问题 · 点击查看"
                    else "发现新版本 v${info?.latestVersion} · 点击查看"
                currentError != null -> currentError
                info != null -> "已是最新版本 v$currentVersion · 点击重新检查"
                else -> "从 GitHub Releases 检查新版本"
            }
        }

    fun onRowClick() {
        if (checking) return
        if (downloading) {
            dialogVisible = true
            return
        }
        if (hasUpdate) {
            dialogVisible = true
            return
        }
        checkNow()
    }

    /**
     * 关于页的检查入口（对齐猫爪音乐）：
     * 有新版本时复用原有下载弹窗；已是最新或连不上时只在关于页行内显示状态，不额外弹报错框。
     */
    fun onAboutRowClick() {
        if (checking) return
        if (downloading || hasUpdate) {
            dialogVisible = true
            return
        }
        checkFromAbout()
    }

    fun checkFromAbout() {
        if (checking || downloading) return
        val myGeneration = ++generation
        info = null
        error = null
        progress = null
        downloadedFile = null
        dialogVisible = false
        checking = true
        scope.launch {
            try {
                val latest = AppUpdater.fetchLatestRelease()
                if (myGeneration != generation) return@launch
                info = latest
                if (latest.isNewerThan(currentVersion)) {
                    downloadedFile = AppUpdater.cachedApk(context, latest)
                    error = null
                    dialogVisible = true
                } else {
                    dialogVisible = false
                }
            } catch (t: Throwable) {
                if (t is CancellationException) throw t
                if (myGeneration != generation) return@launch
                error = "检查更新失败：${t.message ?: t.javaClass.simpleName}"
                dialogVisible = false
            } finally {
                if (myGeneration == generation) checking = false
            }
        }
    }

    fun checkNow() {
        if (checking || downloading) return
        val myGeneration = ++generation
        info = null
        error = null
        progress = null
        downloadedFile = null
        dialogVisible = false
        checking = true
        scope.launch {
            try {
                val latest = AppUpdater.fetchLatestRelease()
                if (myGeneration != generation) return@launch
                info = latest
                if (latest.isNewerThan(currentVersion)) {
                    downloadedFile = AppUpdater.cachedApk(context, latest)
                    error = null
                    dialogVisible = true
                } else {
                    dialogVisible = false
                    snackbar.show("当前已是最新版本 v$currentVersion")
                }
            } catch (t: Throwable) {
                if (t is CancellationException) throw t
                if (myGeneration != generation) return@launch
                error = "检查更新失败：${t.message ?: t.javaClass.simpleName}"
                dialogVisible = true
            } finally {
                if (myGeneration == generation) checking = false
            }
        }
    }

    fun startDownload() {
        val target = info ?: return
        if (downloading) return
        if (!target.hasApk) {
            error = "这个版本没有提供安卓 APK，请从发布页下载"
            return
        }
        if (downloadedFile == null) {
            downloadedFile = AppUpdater.cachedApk(context, target)
        }
        if (downloadedFile != null) {
            error = null
            return
        }
        val myGeneration = generation
        error = null
        progress = AppUpdateProgress(0, target.apkSize ?: -1, 0.0, "连接中…")
        downloading = true
        downloadJob = scope.launch {
            try {
                val file = AppUpdater.downloadApk(context, target) { latestProgress ->
                    if (myGeneration == generation) progress = latestProgress
                }
                if (myGeneration != generation) return@launch
                downloadedFile = file
                snackbar.show(if (dialogVisible) "更新包已下载并通过校验" else "更新包已就绪，点击「检查更新」安装")
            } catch (t: Throwable) {
                if (t is CancellationException) throw t
                if (myGeneration == generation) {
                    error = "下载失败：${t.message ?: t.javaClass.simpleName}"
                    snackbar.show(error!!)
                }
            } finally {
                if (myGeneration == generation) {
                    downloading = false
                    downloadJob = null
                }
            }
        }
    }

    fun cancelDownload() {
        if (!downloading) return
        generation++
        downloadJob?.cancel()
        downloadJob = null
        downloading = false
        progress = null
        error = null
        snackbar.show("已取消下载")
    }

    fun primaryAction() {
        val ready = downloadedFile
        if (ready != null) {
            if (!ready.isFile) {
                downloadedFile = null
                error = "安装包已被清理，请重新下载"
                snackbar.show(error!!)
                return
            }
            val installError = AppUpdater.installApk(context, ready)
            error = installError
            if (installError == null) {
                dialogVisible = false
                snackbar.show("已打开系统安装界面，按提示完成覆盖安装")
            } else {
                snackbar.show(installError)
            }
            return
        }
        val current = info ?: return
        if (!current.hasApk) {
            openReleasePage()
            return
        }
        startDownload()
    }

    fun retry() {
        if (info == null) {
            checkNow()
            return
        }
        if (downloadedFile != null) {
            primaryAction()
            return
        }
        error = null
        startDownload()
    }

    fun dismissDialog() {
        val wasDownloading = downloading
        dialogVisible = false
        if (!wasDownloading) error = null
    }

    fun openReleasePage() {
        val url = info?.releasePageUrl ?: AppUpdater.RELEASES_PAGE
        val openError = AppUpdater.openReleasePage(context, url)
        if (openError != null) {
            error = openError
            snackbar.show(openError)
        }
    }
}

@Composable
fun rememberAppUpdateCenter(): AppUpdateCenter {
    val context = LocalContext.current.applicationContext
    val scope = rememberCoroutineScope()
    val snackbar = LocalSnackbar.current
    return remember(context, scope, snackbar) {
        AppUpdateCenter(context, scope, snackbar, BuildConfig.VERSION_NAME)
    }
}

@Composable
fun AppUpdateDialog(center: AppUpdateCenter) {
    if (!center.dialogVisible) return
    val colors = CatClaw.colors
    val info = center.info
    val error = center.error
    if (info == null) {
        if (error == null) return
        AlertDialog(
            onDismissRequest = { center.dismissDialog() },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = colors.surface,
            titleContentColor = colors.textPrimary,
            title = { Text("检查更新失败", style = MaterialTheme.typography.titleMedium) },
            text = {
                Column {
                    Text(error, style = MaterialTheme.typography.bodyMedium, color = colors.textSecondary)
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        "已依次尝试 GitHub 直连和可用镜像。也可以直接打开发布页手动下载安装包。",
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textTertiary,
                    )
                }
            },
            confirmButton = { PrimaryButton(text = "重试", onClick = { center.retry() }) },
            dismissButton = {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = { center.openReleasePage() }) {
                        Text("发布页", color = colors.textSecondary)
                    }
                    TextButton(onClick = { center.dismissDialog() }) {
                        Text("关闭", color = colors.textSecondary)
                    }
                }
            },
            tonalElevation = 0.dp,
        )
        return
    }

    val downloading = center.downloading
    AlertDialog(
        onDismissRequest = { center.dismissDialog() },
        shape = RoundedCornerShape(Radius.lg),
        containerColor = colors.surface,
        titleContentColor = colors.textPrimary,
        title = {
            Column {
                Text(
                    "发现新版本 v${info.latestVersion}",
                    style = MaterialTheme.typography.titleMedium,
                )
                Spacer(Modifier.height(2.dp))
                Text(
                    "当前 v${center.currentVersion}  →  最新 v${info.latestVersion} · APK ${info.displaySize}",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                )
            }
        },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(max = 380.dp)
                    .verticalScroll(rememberScrollState()),
            ) {
                if (downloading || center.downloadedFile != null) {
                    UpdateDownloadBlock(center)
                    Spacer(Modifier.height(Space.md))
                }
                if (error != null) {
                    UpdateMessage(error, color = colors.danger)
                    Spacer(Modifier.height(Space.sm))
                }
                if (center.downloadedFile != null && !downloading) {
                    UpdateMessage("安装包已通过大小与 SHA-256 校验，点击「安装更新」打开系统安装器。", color = colors.success)
                    Spacer(Modifier.height(Space.sm))
                }
                Text(
                    text = info.releaseNotes,
                    style = MaterialTheme.typography.bodySmall,
                    color = colors.textSecondary,
                )
                if (info.sha256.isNullOrBlank() && info.hasApk) {
                    Spacer(Modifier.height(Space.sm))
                    UpdateMessage("该版本未提供 SHA-256；安装时系统仍会校验 APK 签名。", color = colors.textTertiary)
                }
            }
        },
        confirmButton = {
            when {
                downloading -> SecondaryButton(text = "取消下载", onClick = { center.cancelDownload() })
                center.downloadedFile != null -> PrimaryButton(text = "安装更新", onClick = { center.primaryAction() })
                error != null && info.hasApk -> PrimaryButton(text = "重试下载", onClick = { center.retry() })
                info.hasApk -> PrimaryButton(text = "下载并安装", onClick = { center.primaryAction() })
                else -> PrimaryButton(text = "打开发布页", onClick = { center.primaryAction() })
            }
        },
        dismissButton = {
            if (!downloading) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = { center.openReleasePage() }) {
                        Text("发布页", color = colors.textSecondary)
                    }
                    TextButton(onClick = { center.dismissDialog() }) {
                        Text("稍后", color = colors.textSecondary)
                    }
                }
            }
        },
        tonalElevation = 0.dp,
    )
}

@Composable
private fun UpdateDownloadBlock(center: AppUpdateCenter) {
    val colors = CatClaw.colors
    val p = center.progress
    val downloading = center.downloading
    val fraction = p?.fraction
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(Radius.sm))
            .background(colors.surfaceElevated)
            .border(1.dp, colors.hairline, RoundedCornerShape(Radius.sm))
            .padding(Space.md),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = if (downloading) "正在下载更新" else "更新包已就绪",
                style = MaterialTheme.typography.labelMedium,
                color = colors.textPrimary,
            )
            Spacer(Modifier.weight(1f))
            if (downloading && p?.total != null && p.total > 0) {
                Text(
                    "${p.percent}%",
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.brand,
                )
            }
            if (downloading) {
                Spacer(Modifier.width(Space.sm))
                CircularProgressIndicator(
                    modifier = Modifier.size(14.dp),
                    strokeWidth = 2.dp,
                    color = colors.brand,
                )
            }
        }
        Spacer(Modifier.height(Space.sm))
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(4.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(colors.surfaceSunken),
        ) {
            if (fraction != null && fraction > 0f) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth(fraction)
                        .height(4.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .background(colors.brand),
                )
            }
        }
        val detail = buildString {
            if (p != null) {
                append(AppUpdater.formatBytes(p.downloaded))
                append(" / ")
                append(if (p.total > 0) AppUpdater.formatBytes(p.total) else "未知大小")
                val speed = if (downloading) AppUpdater.formatSpeed(p.bytesPerSecond) else ""
                if (speed.isNotEmpty()) append(" · $speed")
                if (downloading && p.source.isNotBlank()) append(" · ${p.source}")
            } else {
                append("正在连接更新源…")
            }
            if (!downloading && center.downloadedFile != null) append(" · SHA-256 校验通过")
        }
        Spacer(Modifier.height(Space.sm))
        Text(
            text = detail,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textSecondary,
        )
    }
}

@Composable
private fun UpdateMessage(text: String, color: androidx.compose.ui.graphics.Color) {
    Text(
        text = text,
        style = MaterialTheme.typography.bodySmall,
        color = color,
    )
}
