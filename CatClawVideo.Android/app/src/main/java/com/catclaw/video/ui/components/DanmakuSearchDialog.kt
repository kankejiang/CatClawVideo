package com.catclaw.video.ui.components

import android.content.Context
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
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
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.danmaku.DanmakuApi
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 弹幕搜索（移植 TVBox 的 SearchDanmuDialog）。
 *
 * <p>打开即按片名搜索；列表来自内置弹弹play 镜像或自定义接口。
 * 选中一条后把弹幕内容交给播放页解析，「自动匹配」则按片名 + 集数直接取。</p>
 */
@Composable
fun DanmakuSearchDialog(
    context: Context,
    title: String,
    episode: String,
    configTemplate: String?,
    onDismiss: () -> Unit,
    onPick: (content: String) -> Unit,
) {
    val colors = CatClaw.colors
    val scope = rememberCoroutineScope()

    var query by remember { mutableStateOf(title) }
    var episodeName by remember { mutableStateOf(episode) }
    var results by remember { mutableStateOf<List<DanmakuApi.Result>>(emptyList()) }
    var loading by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var apiHint by remember { mutableStateOf("") }

    fun runSearch() {
        val keyword = query.trim()
        if (keyword.isEmpty() || loading) return
        results = emptyList()
        message = null
        scope.launch {
            loading = true
            apiHint = DanmakuApi.effectiveApi(context, configTemplate)
            runCatching {
                withContext(Dispatchers.IO) {
                    DanmakuApi.searchList(context, keyword, episodeName.trim(), configTemplate)
                }
            }
                .onSuccess {
                    results = it
                    if (it.isEmpty()) message = "没有找到弹幕，可试「自动匹配」"
                }
                .onFailure { message = "搜索失败：${it.message}" }
            loading = false
        }
    }

    fun autoMatch() {
        val keyword = query.trim()
        if (keyword.isEmpty() || loading) return
        message = null
        scope.launch {
            loading = true
            apiHint = DanmakuApi.effectiveApi(context, configTemplate)
            runCatching {
                withContext(Dispatchers.IO) {
                    DanmakuApi.search(context, keyword, episodeName.trim(), configTemplate)
                }
            }.onSuccess { content ->
                if (content.isNullOrBlank()) {
                    message = "自动匹配没有找到弹幕"
                } else {
                    onPick(content)
                }
            }.onFailure { message = "加载失败：${it.message}" }
            loading = false
        }
    }

    fun load(item: DanmakuApi.Result) {
        if (loading) return
        message = null
        scope.launch {
            loading = true
            runCatching {
                withContext(Dispatchers.IO) { DanmakuApi.load(item) }
            }
                .onSuccess { content ->
                    if (content.isNullOrBlank()) {
                        message = "该条目没有弹幕内容"
                    } else {
                        onPick(content)
                    }
                }
                .onFailure { message = "加载失败：${it.message}" }
            loading = false
        }
    }

    LaunchedEffect(Unit) {
        if (query.isNotBlank()) runSearch()
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(Radius.lg),
        containerColor = colors.surface,
        titleContentColor = colors.textPrimary,
        title = { Text("搜索弹幕") },
        text = {
            Column {
                CatClawTextField(
                    value = query,
                    onValueChange = { query = it },
                    label = "片名",
                    singleLine = true,
                )
                Spacer(Modifier.height(Space.sm))
                CatClawTextField(
                    value = episodeName,
                    onValueChange = { episodeName = it },
                    label = "集名 / 集数",
                    placeholder = "可留空，自动匹配整季",
                    singleLine = true,
                )
                Spacer(Modifier.height(Space.sm))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = { runSearch() }, enabled = !loading) {
                        Text("搜索", color = colors.brand)
                    }
                    TextButton(onClick = { autoMatch() }, enabled = !loading) {
                        Text("自动匹配", color = colors.brandSecondary)
                    }
                    Spacer(Modifier.weight(1f))
                    if (loading) {
                        CircularProgressIndicator(
                            color = colors.brand,
                            strokeWidth = 2.dp,
                            modifier = Modifier.height(18.dp).width(18.dp),
                        )
                    }
                }
                if (apiHint.isNotBlank()) {
                    Text(
                        text = "接口：${apiHint.removePrefix("https://").removePrefix("http://")}",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textTertiary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                message?.let {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = it,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                    )
                }
                if (results.isNotEmpty()) {
                    Spacer(Modifier.height(Space.sm))
                    LazyColumn(modifier = Modifier.heightIn(max = 260.dp)) {
                        items(results) { item ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(Radius.sm))
                                    .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
                                    .clickable { load(item) }
                                    .padding(horizontal = 8.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(Space.sm),
                            ) {
                                Text(
                                    text = item.name,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = colors.textPrimary,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier.weight(1f),
                                )
                                Text(
                                    text = "加载",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = colors.brand,
                                )
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("关闭", color = colors.brand)
            }
        },
    )
}
