package com.catclaw.video.ui.components

import android.net.Uri
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.subtitle.OnlineSubtitle
import com.catclaw.video.data.subtitle.SubtitleSearch
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.launch

/**
 * 在线字幕搜索（assrt）：搜索 → 选字幕包 → 选文件 → 下载并交给播放器。
 */
@Composable
fun SubtitleSearchDialog(
    title: String,
    onDismiss: () -> Unit,
    onPick: (uri: String, name: String) -> Unit,
    /** 解包时用来匹配具体集名；默认用片名。 */
    preferName: String = title,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val colors = CatClaw.colors

    var query by remember { mutableStateOf(SubtitleSearch.normalizeTitle(title)) }
    var results by remember { mutableStateOf<List<OnlineSubtitle>>(emptyList()) }
    var files by remember { mutableStateOf<List<OnlineSubtitle>>(emptyList()) }
    var opened by remember { mutableStateOf<OnlineSubtitle?>(null) }
    var loading by remember { mutableStateOf(false) }
    var downloading by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }

    fun runSearch() {
        val keyword = query.trim()
        if (keyword.isEmpty() || loading) return
        opened = null
        files = emptyList()
        results = emptyList()
        message = null
        scope.launch {
            loading = true
            runCatching { SubtitleSearch.search(keyword) }
                .onSuccess {
                    results = it
                    if (it.isEmpty()) message = "没有找到匹配字幕"
                }
                .onFailure { message = "搜索失败：${it.message}" }
            loading = false
        }
    }

    fun openResult(item: OnlineSubtitle) {
        if (loading) return
        message = null
        scope.launch {
            loading = true
            runCatching { SubtitleSearch.files(item) }
                .onSuccess {
                    files = it
                    opened = item
                    if (it.isEmpty()) message = "该字幕没有可下载文件"
                }
                .onFailure { message = "打开失败：${it.message}" }
            loading = false
        }
    }

    fun download(item: OnlineSubtitle) {
        if (loading) return
        message = null
        scope.launch {
            loading = true
            downloading = true
            runCatching { SubtitleSearch.download(context, item, preferName = preferName) }
                .onSuccess { file ->
                    onPick(Uri.fromFile(file).toString(), item.name)
                }
                .onFailure { message = "下载失败：${it.message}" }
            downloading = false
            loading = false
        }
    }

    LaunchedEffect(Unit) {
        if (query.isNotBlank()) runSearch()
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(16.dp),
        containerColor = colors.surface,
        titleContentColor = colors.textPrimary,
        title = { Text("在线字幕 · assrt") },
        text = {
            Column(modifier = Modifier.fillMaxWidth()) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = query,
                        onValueChange = { query = it },
                        modifier = Modifier.weight(1f),
                        singleLine = true,
                        textStyle = MaterialTheme.typography.bodySmall,
                        placeholder = { Text("片名", style = MaterialTheme.typography.labelSmall) },
                    )
                    Spacer(Modifier.width(Space.sm))
                    TextButton(onClick = { runSearch() }, enabled = !loading) {
                        Text("搜索", color = colors.brand)
                    }
                }

                message?.let {
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = it,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.danger,
                    )
                }

                if (loading) {
                    Spacer(Modifier.height(Space.sm))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(16.dp),
                            strokeWidth = 2.dp,
                            color = colors.brand,
                        )
                        Spacer(Modifier.width(Space.sm))
                        Text(
                            text = if (downloading) "正在下载字幕…" else "正在加载…",
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.textTertiary,
                        )
                    }
                }

                val current = opened
                if (current != null) {
                    Spacer(Modifier.height(Space.xs))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TextButton(
                            onClick = {
                                opened = null
                                files = emptyList()
                                message = null
                            },
                        ) {
                            Text("← 返回结果", color = colors.brand)
                        }
                        Text(
                            text = current.name,
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.textTertiary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f),
                        )
                    }
                }

                val list = if (current != null) files else results
                if (list.isNotEmpty()) {
                    LazyColumn(
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(max = 300.dp),
                        verticalArrangement = Arrangement.spacedBy(2.dp),
                    ) {
                        items(list, key = { it.url }) { item ->
                            Column(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(8.dp))
                                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                                    .clickable {
                                        if (current == null) openResult(item) else download(item)
                                    }
                                    .padding(horizontal = Space.sm, vertical = 9.dp),
                            ) {
                                Text(
                                    text = item.name,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = colors.textPrimary,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                Text(
                                    text = if (current == null) "字幕包 · 点击选择" else "点击下载",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = colors.textTertiary,
                                )
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("关闭", color = colors.textSecondary)
            }
        },
    )
}
