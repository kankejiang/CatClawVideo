package com.catclaw.video.data.offline

import android.content.Context
import com.catclaw.video.data.net.Http
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.net.URI

/** 离线下载任务（直链文件断点续传，或 m3u8 分片本地化）。 */
data class OfflineTask(
    val id: String,
    val title: String,
    val url: String,
    val filePath: String,
    val mimeType: String = "video/*",
    val isHls: Boolean = false,
    val status: String = "queued",
    val downloaded: Long = 0,
    val total: Long = 0,
    val error: String = "",
    val createdAt: Long = System.currentTimeMillis(),
)

/**
 * Android 离线下载队列（对齐 Windows `OfflineDownloadService`）：
 * 串行下载、直链 HTTP Range 断点续传、HLS 分片本地化，状态持久化到 SharedPreferences。
 */
object OfflineDownloadManager {
    private const val PREFS = "catclaw_offline_downloads"
    private const val KEY_TASKS = "tasks"
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _tasks = MutableStateFlow<List<OfflineTask>>(emptyList())
    val tasks: StateFlow<List<OfflineTask>> = _tasks
    private val lock = Any()
    private var loaded = false
    private var workerStarted = false
    private var appContext: Context? = null

    private fun root(context: Context): File {
        val dir = File(context.filesDir, "offline")
        if (!dir.exists()) dir.mkdirs()
        return dir
    }

    private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun ensureLoaded(context: Context) {
        synchronized(lock) {
            appContext = context.applicationContext
            if (loaded) return
            loaded = true
            val list = mutableListOf<OfflineTask>()
            val raw = prefs(context).getString(KEY_TASKS, "[]").orEmpty()
            runCatching {
                val arr = JSONArray(raw)
                for (i in 0 until arr.length()) {
                    val o = arr.optJSONObject(i) ?: continue
                    list.add(
                        OfflineTask(
                            id = o.optString("id"),
                            title = o.optString("title"),
                            url = o.optString("url"),
                            filePath = o.optString("filePath"),
                            mimeType = o.optString("mimeType", "video/*"),
                            isHls = o.optBoolean("isHls"),
                            status = if (o.optString("status") == "downloading") "queued" else o.optString("status"),
                            downloaded = o.optLong("downloaded"),
                            total = o.optLong("total"),
                            error = o.optString("error"),
                            createdAt = o.optLong("createdAt"),
                        )
                    )
                }
            }.onFailure { list.clear() }
            _tasks.value = list
            if (list.any { it.status == "queued" }) ensureWorker(context)
        }
    }

    private fun save(context: Context) {
        val arr = JSONArray()
        _tasks.value.forEach { t ->
            arr.put(JSONObject().apply {
                put("id", t.id); put("title", t.title); put("url", t.url); put("filePath", t.filePath)
                put("mimeType", t.mimeType); put("isHls", t.isHls); put("status", t.status)
                put("downloaded", t.downloaded); put("total", t.total); put("error", t.error)
                put("createdAt", t.createdAt)
            })
        }
        prefs(context).edit().putString(KEY_TASKS, arr.toString()).apply()
    }

    /** 触发已持久化任务加载（幂等）。 */
    fun load(context: Context) = ensureLoaded(context)

    fun enqueue(context: Context, title: String, url: String, mimeType: String = "video/*"): Boolean {
        val clean = url.trim()
        if (!clean.startsWith("http://", true) && !clean.startsWith("https://", true)) return false
        ensureLoaded(context)
        val id = java.util.UUID.randomUUID().toString().replace("-", "").take(12)
        val isHls = clean.contains(".m3u8", ignoreCase = true)
        val ext = if (isHls) ".m3u8" else runCatching {
            val path = URI(clean).path ?: ""
            val dot = path.lastIndexOf('.')
            if (dot >= 0 && path.length - dot <= 6) path.substring(dot).lowercase() else ".mp4"
        }.getOrDefault(".mp4")
        val dir = File(root(context), id).apply { mkdirs() }
        val path = File(dir, if (isHls) "index.m3u8" else "video$ext").absolutePath
        val task = OfflineTask(
            id = id,
            title = if (title.isBlank()) "离线视频" else title.trim(),
            url = clean,
            filePath = path,
            mimeType = if (mimeType.isBlank()) guessMime(ext) else mimeType,
            isHls = isHls,
        )
        synchronized(lock) { _tasks.value = listOf(task) + _tasks.value }
        save(context)
        ensureWorker(context)
        return true
    }

    fun retry(context: Context, id: String) {
        ensureLoaded(context)
        synchronized(lock) {
            _tasks.value = _tasks.value.map { if (it.id == id) it.copy(status = "queued", error = "") else it }
        }
        save(context)
        ensureWorker(context)
    }

    fun remove(context: Context, id: String) {
        ensureLoaded(context)
        val target = _tasks.value.firstOrNull { it.id == id }
        synchronized(lock) { _tasks.value = _tasks.value.filterNot { it.id == id } }
        target?.let { runCatching { File(it.filePath).parentFile?.deleteRecursively() } }
        save(context)
    }

    private fun update(id: String, transform: (OfflineTask) -> OfflineTask) {
        synchronized(lock) {
            _tasks.value = _tasks.value.map { if (it.id == id) transform(it) else it }
        }
    }

    private fun ensureWorker(context: Context) {
        synchronized(lock) {
            if (workerStarted) {
                // 已有 worker 在跑：唤醒由循环轮询 queued 状态完成
                return
            }
            workerStarted = true
        }
        val app = context.applicationContext
        scope.launch {
            try {
                while (true) {
                    val next = synchronized(lock) { _tasks.value.firstOrNull { it.status == "queued" } }
                    if (next == null) {
                        // 空闲 2 秒后退出 worker；下次 enqueue 会重新拉起
                        kotlinx.coroutines.delay(2000)
                        val still = synchronized(lock) {
                            if (_tasks.value.none { it.status == "queued" }) {
                                workerStarted = false
                                true
                            } else false
                        }
                        if (still) break
                        continue
                    }
                    runTask(app, next)
                }
            } catch (_: Throwable) {
                synchronized(lock) { workerStarted = false }
            }
        }
    }

    private suspend fun runTask(context: Context, task: OfflineTask) {
        update(task.id) { it.copy(status = "downloading", error = "") }
        save(context)
        try {
            if (task.isHls) downloadHls(task) else downloadDirect(task)
            val size = File(task.filePath).let { if (it.exists()) it.length() else 0L }
            update(task.id) { it.copy(status = "completed", total = maxOf(it.total, size), downloaded = maxOf(it.downloaded, size)) }
        } catch (t: Throwable) {
            update(task.id) { it.copy(status = "failed", error = t.message ?: t.javaClass.simpleName) }
        }
        appContext?.let { save(it) }
    }

    private fun downloadDirect(task: OfflineTask) {
        val file = File(task.filePath)
        file.parentFile?.mkdirs()
        val existing = if (file.exists()) file.length() else 0L
        val builder = Request.Builder().url(task.url).header("User-Agent", "okhttp/4.x")
        if (existing > 0) builder.header("Range", "bytes=$existing-")
        Http.streamClient.newCall(builder.build()).execute().use { resp ->
            if (resp.code == 416 && existing > 0) {
                update(task.id) { it.copy(downloaded = existing, total = existing) }
                return
            }
            if (!resp.isSuccessful) throw IllegalStateException("HTTP ${resp.code}")
            val append = existing > 0 && resp.code == 206
            val len = resp.body?.contentLength() ?: -1L
            val total = if (append) existing + len.coerceAtLeast(0) else len
            var written = if (append) existing else 0L
            update(task.id) { it.copy(downloaded = written, total = if (total > 0) total else it.total) }
            resp.body?.byteStream()?.use { input ->
                FileOutputStream(file, append).use { out ->
                    val buf = ByteArray(64 * 1024)
                    var lastReport = written
                    while (true) {
                        val read = input.read(buf)
                        if (read <= 0) break
                        out.write(buf, 0, read)
                        written += read
                        if (written - lastReport >= 512 * 1024) {
                            lastReport = written
                            update(task.id) { it.copy(downloaded = written) }
                        }
                    }
                }
            }
            update(task.id) { it.copy(downloaded = written, total = if (total > 0) total else written) }
        }
    }

    private fun downloadHls(task: OfflineTask) {
        val dir = File(task.filePath).parentFile ?: throw IllegalStateException("下载目录不存在")
        dir.mkdirs()
        var playlistUrl = task.url
        var playlist = Http.getText(playlistUrl, ua = "okhttp/4.x").body
        if (playlist.contains("#EXT-X-STREAM-INF")) {
            val lines = playlist.split('\n').map { it.trim() }
            val next = lines.indexOfFirst { it.startsWith("#EXT-X-STREAM-INF") }
                .let { idx -> lines.drop(idx + 1).firstOrNull { it.isNotEmpty() && !it.startsWith("#") } }
            if (next != null) {
                playlistUrl = URI(playlistUrl).resolve(next).toString()
                playlist = Http.getText(playlistUrl, ua = "okhttp/4.x").body
            }
        }
        val base = URI(playlistUrl)
        val out = mutableListOf<String>()
        var keyIndex = 0; var segIndex = 0
        val totalSegs = playlist.lines().count { it.trim().isNotEmpty() && !it.trim().startsWith("#") }
        var done = 0
        val rawLines = playlist.replace("\r\n", "\n").split('\n')
        for (raw in rawLines) {
            val line = raw.trim()
            if (line.isEmpty()) { out.add(""); continue }
            if (line.startsWith("#")) {
                var rewritten = line
                val uriMatch = Regex("URI=\"([^\"]+)\"").find(line)
                if ((line.startsWith("#EXT-X-KEY") || line.startsWith("#EXT-X-MAP")) && uriMatch != null) {
                    val remote = base.resolve(uriMatch.groupValues[1]).toString()
                    val name = if (line.startsWith("#EXT-X-KEY")) "key_${keyIndex++}.key"
                               else "init_${keyIndex++}.mp4"
                    downloadToFile(remote, File(dir, name))
                    rewritten = line.replace(uriMatch.value, "URI=\"$name\"")
                }
                out.add(rewritten)
                continue
            }
            val segUri = base.resolve(line)
            val ext = segUri.path?.substringAfterLast('.', "")?.takeIf { it.length in 1..4 } ?: "ts"
            val name = "seg_${"%05d".format(segIndex++)}.$ext"
            downloadToFile(segUri.toString(), File(dir, name))
            out.add(name)
            done++
            update(task.id) { it.copy(downloaded = done.toLong(), total = totalSegs.toLong()) }
        }
        File(task.filePath).writeText(out.joinToString("\n"))
    }

    private fun downloadToFile(url: String, file: File) {
        if (file.exists() && file.length() > 0) return
        val req = Request.Builder().url(url).header("User-Agent", "okhttp/4.x").build()
        Http.streamClient.newCall(req).execute().use { resp ->
            if (!resp.isSuccessful) throw IllegalStateException("HTTP ${resp.code}")
            val tmp = File(file.absolutePath + ".part")
            resp.body?.byteStream()?.use { input ->
                FileOutputStream(tmp).use { out -> input.copyTo(out, 64 * 1024) }
            }
            tmp.renameTo(file)
        }
    }

    private fun guessMime(ext: String): String = when (ext.lowercase()) {
        ".mp4", ".m4v" -> "video/mp4"
        ".mkv" -> "video/x-matroska"
        ".webm" -> "video/webm"
        ".ts" -> "video/mp2t"
        ".m3u8" -> "application/x-mpegURL"
        else -> "video/*"
    }
}
