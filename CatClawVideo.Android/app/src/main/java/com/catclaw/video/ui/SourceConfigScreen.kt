package com.catclaw.video.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodSite
import kotlinx.coroutines.launch

/**
 * 源配置页：添加订阅地址、查看已解析站点、切换站点。
 * 对应 MAUI 版 `SourceConfigPage`。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SourceConfigScreen(
    container: AppContainer,
    onBack: () -> Unit,
) {
    var input by remember { mutableStateOf("") }
    val sites by container.sites.collectAsStateWithLifecycle()
    val loading by container.loading.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val scope = rememberCoroutineScope()
    var message by remember { mutableStateOf<String?>(null) }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("源配置") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "返回")
                    }
                },
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(16.dp),
        ) {
            Text(
                "粘贴 TVBox / 影视仓订阅地址，或猫爪源 JSON 路径",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurface.copy(alpha = 0.7f),
            )
            Spacer(Modifier.height(8.dp))
            OutlinedTextField(
                value = input,
                onValueChange = { input = it },
                label = { Text("订阅地址") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            Spacer(Modifier.height(10.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Button(
                    enabled = !loading && input.isNotBlank(),
                    onClick = {
                        message = null
                        scope.launch {
                            val r = container.loadSubscription(input.trim())
                            message = r.fold(
                                onSuccess = { "已解析 ${it.size} 个站点（可播 ${it.count { s -> s.playable }} 个）" },
                                onFailure = { it.message ?: "解析失败" },
                            )
                        }
                    },
                ) {
                    if (loading) {
                        CircularProgressIndicator(modifier = Modifier.width(16.dp).height(16.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.width(8.dp))
                    }
                    Text("加载订阅")
                }
            }

            message?.let {
                Spacer(Modifier.height(8.dp))
                Text(it, style = MaterialTheme.typography.bodySmall)
            }
            error?.let {
                Spacer(Modifier.height(8.dp))
                Text(
                    it,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.error,
                )
            }

            if (sites.isNotEmpty()) {
                Spacer(Modifier.height(16.dp))
                Text("站点（${sites.count { it.playable }}/${sites.size} 可播）", style = MaterialTheme.typography.titleSmall)
                Spacer(Modifier.height(6.dp))
                LazyColumn(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(sites, key = { it.key }) { site ->
                        SiteRow(
                            site = site,
                            selected = site.key == currentSite?.key,
                            onClick = {
                                if (!site.playable) {
                                    message = site.statusNote
                                } else {
                                    scope.launch { container.selectSite(site) }
                                    message = "已切换到 ${site.name}"
                                }
                            },
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SiteRow(site: VodSite, selected: Boolean, onClick: () -> Unit) {
    Card(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = (if (selected) "● " else "") + site.name,
                    style = MaterialTheme.typography.bodyMedium,
                )
                val note = site.statusNote
                Text(
                    text = note ?: when {
                        site.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR -> "jar 爬虫源"
                        site.type == 1 -> "MacCMS json"
                        site.type == 0 -> "MacCMS xml"
                        else -> "type ${site.type}"
                    },
                    style = MaterialTheme.typography.labelSmall,
                    color = if (note != null) MaterialTheme.colorScheme.error
                    else MaterialTheme.colorScheme.onSurface.copy(alpha = 0.6f),
                )
            }
            TextButton(onClick = onClick) {
                Text(if (site.playable) "使用" else "详情")
            }
        }
    }
}
