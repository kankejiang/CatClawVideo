package com.catclaw.video.ui.components

import android.content.Intent
import android.net.Uri
import android.webkit.MimeTypeMap
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import com.catclaw.video.data.offline.OfflineDownloadManager
import com.catclaw.video.data.offline.OfflineTask
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.delay
import java.io.File

/**
 * 离线下载管理弹窗：查看队列进度、重试 / 删除，完成后可用系统播放器打开本地文件。
 */
@Composable
fun OfflineDownloadsDialog(onDismiss: () -> Unit) {
    val context = LocalContext.current
    val colors = CatClaw.colors
    var tasks by remember { mutableStateOf(OfflineDownloadManager.tasks.value) }
    LaunchedEffect(Unit) {
        OfflineDownloadManager.load(context)
        while (true) {
            tasks = OfflineDownloadManager.tasks.value
            delay(500)
        }
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = colors.surface,
        shape = RoundedCornerShape(com.catclaw.video.ui.theme.Radius.lg),
        title = { Text("离线下载", color = colors.textPrimary) },
        text = {
            Column(modifier = Modifier.heightIn(max = 360.dp).verticalScroll(rememberScrollState())) {
                if (tasks.isEmpty()) {
                    Text(
                        "还没有离线任务。在播放页点「下载」即可把当前线路加入队列。",
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textSecondary,
                    )
                }
                tasks.forEach { task ->
                    Column(modifier = Modifier.fillMaxWidth().padding(vertical = Space.xs)) {
                        Text(
                            task.title,
                            style = MaterialTheme.typography.bodySmall,
                            fontWeight = FontWeight.SemiBold,
                            color = colors.textPrimary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        val status = when (task.status) {
                            "queued" -> "排队中"
                            "downloading" -> if (task.total > 0) {
                                val pct = (task.downloaded * 100 / task.total).coerceIn(0, 100)
                                "下载中 $pct% · ${formatOfflineSize(task.downloaded)} / ${formatOfflineSize(task.total)}"
                            } else "下载中 · ${formatOfflineSize(task.downloaded)}"
                            "completed" -> "已完成 · ${formatOfflineSize(task.downloaded)}"
                            else -> "失败：${task.error.ifBlank { "未知错误" }}"
                        }
                        Text(status, style = MaterialTheme.typography.labelSmall, color = colors.textTertiary)
                        if (task.status == "downloading" && task.total > 0) {
                            Spacer(Modifier.height(4.dp))
                            LinearProgressIndicator(
                                progress = { (task.downloaded.toFloat() / task.total).coerceIn(0f, 1f) },
                                modifier = Modifier.fillMaxWidth(),
                                color = colors.brand,
                            )
                        }
                        Row(horizontalArrangement = Arrangement.spacedBy(Space.xs)) {
                            if (task.status == "completed") {
                                TextButton(onClick = { playOffline(context, task) }) {
                                    Text("播放", color = colors.brand)
                                }
                            }
                            if (task.status == "failed") {
                                TextButton(onClick = { OfflineDownloadManager.retry(context, task.id) }) {
                                    Text("重试", color = colors.brand)
                                }
                            }
                            TextButton(onClick = { OfflineDownloadManager.remove(context, task.id) }) {
                                Text("删除", color = colors.textSecondary)
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("关闭", color = colors.brand) }
        },
    )
}

private fun playOffline(context: android.content.Context, task: OfflineTask) {
    val file = File(task.filePath)
    if (!file.exists()) return
    runCatching {
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", file)
        val mime = if (task.mimeType.isNotBlank()) task.mimeType else {
            MimeTypeMap.getSingleton().getMimeTypeFromExtension(file.extension.lowercase()) ?: "video/*"
        }
        val intent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, mime)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        context.startActivity(Intent.createChooser(intent, "选择播放器"))
    }
}

private fun formatOfflineSize(bytes: Long): String = when {
    bytes >= 1024L * 1024 * 1024 -> "%.2f GB".format(bytes / 1024.0 / 1024 / 1024)
    bytes >= 1024L * 1024 -> "%.1f MB".format(bytes / 1024.0 / 1024)
    bytes >= 1024 -> "${bytes / 1024} KB"
    else -> "$bytes B"
}
