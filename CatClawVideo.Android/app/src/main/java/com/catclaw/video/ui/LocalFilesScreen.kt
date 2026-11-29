package com.catclaw.video.ui

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.VideoLibrary
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import com.catclaw.video.data.local.LocalFiles
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.SecondaryButton
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Space

/**
 * 本地视频页（移植 TVBox `LocalFileActivity`）。
 *
 * <p>列表来自系统媒体库；「选择文件」用 SAF 打开任意位置的文件并直接起播。
 * 本地文件没有站点归属，播放页用直链模式（`directUrl`）并跳过观看记录。</p>
 */
@Composable
fun LocalFilesScreen(
    onBack: () -> Unit,
    onPlay: (LocalFiles.LocalVideo) -> Unit,
) {
    val context = LocalContext.current
    val snackbar = LocalSnackbar.current

    val permission = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        Manifest.permission.READ_MEDIA_VIDEO
    } else {
        Manifest.permission.READ_EXTERNAL_STORAGE
    }
    var granted by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED
        )
    }
    var loading by remember { mutableStateOf(granted) }
    var videos by remember { mutableStateOf<List<LocalFiles.LocalVideo>>(emptyList()) }
    var epoch by remember { mutableStateOf(0) }

    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { ok ->
        granted = ok
        if (ok) {
            epoch++
        } else {
            snackbar.show("未授权时只能通过「选择文件」播放")
        }
    }

    val picker = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri != null) onPlay(LocalFiles.fromPickedUri(context, uri))
    }

    LaunchedEffect(granted, epoch) {
        if (!granted) {
            loading = false
            videos = emptyList()
            return@LaunchedEffect
        }
        loading = true
        videos = LocalFiles.query(context)
        loading = false
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "本地视频",
                subtitle = "LOCAL FILES",
                onBack = onBack,
            )
        },
    ) {
        Column(modifier = Modifier.fillMaxSize()) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = Space.screenH, vertical = Space.sm),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(Space.sm),
            ) {
                Text(
                    text = when {
                        !granted -> "未授权读取媒体库"
                        loading -> "正在读取媒体库…"
                        else -> "媒体库共 ${videos.size} 个视频"
                    },
                    style = MaterialTheme.typography.labelMedium,
                    color = CatClaw.colors.textSecondary,
                    modifier = Modifier.weight(1f),
                )
                if (granted) {
                    GhostButton(text = "刷新", onClick = { epoch++ })
                }
                SecondaryButton(
                    text = "选择文件",
                    icon = Icons.Default.FolderOpen,
                    onClick = { picker.launch(arrayOf("video/*")) },
                )
            }

            Text(
                text = "支持媒体库视频与系统文件选择器；Android/data 等受保护目录需要先导出。",
                style = MaterialTheme.typography.labelSmall,
                color = CatClaw.colors.textTertiary,
                modifier = Modifier.padding(horizontal = Space.screenH),
            )
            Spacer(Modifier.height(Space.sm))

            Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
                when {
                    loading -> Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center,
                    ) {
                        CircularProgressIndicator(color = CatClaw.colors.brand)
                    }
                    !granted -> EmptyState(
                        icon = Icons.Default.VideoLibrary,
                        title = "允许读取本地视频",
                        description = "授权后可以列出媒体库里的影片；也可以直接用「选择文件」打开任意视频。",
                        actionText = "授权读取",
                        onAction = { permissionLauncher.launch(permission) },
                    )
                    videos.isEmpty() -> EmptyState(
                        icon = Icons.Default.VideoLibrary,
                        title = "媒体库里还没有视频",
                        description = "把视频放进 Movies / Download 目录后刷新，或直接用系统文件选择器打开。",
                        actionText = "选择文件",
                        onAction = { picker.launch(arrayOf("video/*")) },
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
                        items(videos, key = { it.id }) { video ->
                            LocalVideoRow(video = video, onClick = { onPlay(video) })
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun LocalVideoRow(
    video: LocalFiles.LocalVideo,
    onClick: () -> Unit,
) {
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
        verticalAlignment = Alignment.CenterVertically,
    ) {
        CoverImage(
            url = video.uri,
            contentDescription = video.title,
            modifier = Modifier
                .width(104.dp)
                .height(58.dp)
                .clip(RoundedCornerShape(8.dp)),
        )
        Spacer(Modifier.width(12.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = video.title,
                style = MaterialTheme.typography.labelLarge,
                color = colors.textPrimary,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            val meta = listOfNotNull(
                LocalFiles.formatDuration(video.durationMs).takeIf { it.isNotBlank() },
                LocalFiles.formatSize(video.sizeBytes).takeIf { it.isNotBlank() },
            ).joinToString(" · ")
            if (meta.isNotBlank()) {
                Spacer(Modifier.height(3.dp))
                Text(
                    text = meta,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        Icon(
            Icons.Default.VideoLibrary,
            contentDescription = null,
            tint = colors.textTertiary,
            modifier = Modifier.size(18.dp),
        )
    }
}
