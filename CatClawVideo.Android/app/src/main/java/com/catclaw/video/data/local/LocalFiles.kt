package com.catclaw.video.data.local

import android.content.ContentUris
import android.content.Context
import android.net.Uri
import android.provider.MediaStore
import android.provider.OpenableColumns
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 本地视频（移植 TVBox `LocalFileActivity` 的媒体库部分）。
 *
 * <p>原版是自己遍历外部存储目录；Android 10+ 分区存储下应用不能随便读
 * `/sdcard`，这里改用系统媒体库 [MediaStore]：只列已索引的视频，
 * 另外允许用 SAF（系统文件选择器）打开任意位置的文件。</p>
 */
object LocalFiles {

    data class LocalVideo(
        val id: String,
        val title: String,
        val uri: String,
        val durationMs: Long,
        val sizeBytes: Long,
    )

    /** 查询媒体库里的视频，按修改时间倒序。 */
    suspend fun query(context: Context, limit: Int = 300): List<LocalVideo> =
        withContext(Dispatchers.IO) {
            runCatching {
                val projection = arrayOf(
                    MediaStore.Video.Media._ID,
                    MediaStore.Video.Media.DISPLAY_NAME,
                    MediaStore.Video.Media.DURATION,
                    MediaStore.Video.Media.SIZE,
                )
                val list = mutableListOf<LocalVideo>()
                context.contentResolver.query(
                    MediaStore.Video.Media.EXTERNAL_CONTENT_URI,
                    projection,
                    null,
                    null,
                    "${MediaStore.Video.Media.DATE_MODIFIED} DESC",
                )?.use { cursor ->
                    val idCol = cursor.getColumnIndexOrThrow(MediaStore.Video.Media._ID)
                    val nameCol = cursor.getColumnIndexOrThrow(MediaStore.Video.Media.DISPLAY_NAME)
                    val durationCol = cursor.getColumnIndexOrThrow(MediaStore.Video.Media.DURATION)
                    val sizeCol = cursor.getColumnIndexOrThrow(MediaStore.Video.Media.SIZE)
                    while (cursor.moveToNext() && list.size < limit) {
                        val id = cursor.getLong(idCol)
                        val name = cursor.getString(nameCol).orEmpty()
                        if (name.isBlank()) continue
                        val uri = ContentUris.withAppendedId(
                            MediaStore.Video.Media.EXTERNAL_CONTENT_URI,
                            id,
                        )
                        list += LocalVideo(
                            id = "media-$id",
                            title = name.substringBeforeLast('.').ifBlank { name },
                            uri = uri.toString(),
                            durationMs = cursor.getLong(durationCol).coerceAtLeast(0),
                            sizeBytes = cursor.getLong(sizeCol).coerceAtLeast(0),
                        )
                    }
                }
                list
            }.getOrDefault(emptyList())
        }

    /** 把 SAF 选中的文件转成播放条目（名字取 OpenableColumns，取不到用路径末段）。 */
    fun fromPickedUri(context: Context, uri: Uri): LocalVideo {
        var name = uri.lastPathSegment.orEmpty()
        var size = 0L
        runCatching {
            context.contentResolver.query(
                uri,
                arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE),
                null,
                null,
                null,
            )?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val nameCol = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (nameCol >= 0) name = cursor.getString(nameCol).orEmpty()
                    val sizeCol = cursor.getColumnIndex(OpenableColumns.SIZE)
                    if (sizeCol >= 0) size = cursor.getLong(sizeCol)
                }
            }
        }
        val title = name.substringBeforeLast('.').ifBlank { name.ifBlank { "本地视频" } }
        return LocalVideo(
            id = "saf-${uri.hashCode()}",
            title = title,
            uri = uri.toString(),
            durationMs = 0,
            sizeBytes = size.coerceAtLeast(0),
        )
    }

    /** 时长文案：45:12 / 1:05:20。 */
    fun formatDuration(ms: Long): String {
        if (ms <= 0) return ""
        val total = ms / 1000
        val h = total / 3600
        val m = (total % 3600) / 60
        val s = total % 60
        return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%d:%02d".format(m, s)
    }

    /** 文件大小文案：12.3 MB / 1.2 GB。 */
    fun formatSize(bytes: Long): String {
        if (bytes <= 0) return ""
        val units = listOf("B", "KB", "MB", "GB", "TB")
        var value = bytes.toDouble()
        var index = 0
        while (value >= 1024 && index < units.lastIndex) {
            value /= 1024
            index++
        }
        return if (index == 0) "${bytes} B" else "%.1f %s".format(value, units[index])
    }
}
