package com.catclaw.video.data.transfer

import android.content.Context
import com.catclaw.video.data.net.Http
import com.catclaw.video.data.prefs.Prefs
import okhttp3.Credentials
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * WebDAV 配置云备份（对齐 Windows `WebDavBackupService`）。
 * 上传/下载 [ConfigBackup] 导出的 JSON 到用户配置的 WebDAV 地址。
 */
object WebDavBackup {
    private const val FILE_NAME = "catclaw-backup.json"

    private fun target(url: String): String {
        val clean = url.trim().trimEnd('/')
        return if (clean.endsWith(".json", ignoreCase = true)) clean else "$clean/$FILE_NAME"
    }

    private fun request(url: String, user: String, pass: String): Request.Builder {
        val builder = Request.Builder().url(url).header("User-Agent", "CatClawVideo/1.0")
        if (user.isNotEmpty() || pass.isNotEmpty()) {
            builder.header("Authorization", Credentials.basic(user, pass))
        }
        return builder
    }

    private fun checkConfigured(url: String): String {
        val clean = url.trim()
        require(clean.startsWith("http://", true) || clean.startsWith("https://", true)) {
            "请先填写 http(s) 开头的 WebDAV 地址"
        }
        return clean
    }

    fun test(url: String, user: String, pass: String): Result<String> = runCatching {
        val clean = checkConfigured(url)
        val req = request(clean.trimEnd('/') + "/", user, pass)
            .method("PROPFIND", null).header("Depth", "0").build()
        Http.streamClient.newCall(req).execute().use { resp ->
            when {
                resp.isSuccessful || resp.code == 207 -> "连接成功，WebDAV 账号可用"
                resp.code == 401 -> throw IllegalStateException("账号或密码不正确（HTTP 401）")
                resp.code == 404 -> throw IllegalStateException("WebDAV 地址不存在（HTTP 404）")
                else -> throw IllegalStateException("WebDAV 返回 HTTP ${resp.code}")
            }
        }
    }

    fun upload(context: Context, url: String, user: String, pass: String): Result<String> = runCatching {
        val clean = checkConfigured(url)
        val json = ConfigBackup.exportJson(context)
        val body = json.toRequestBody("application/json; charset=utf-8".toMediaType())
        val req = request(target(clean), user, pass).put(body).build()
        Http.streamClient.newCall(req).execute().use { resp ->
            if (resp.code == 401) throw IllegalStateException("WebDAV 账号或密码不正确（HTTP 401）")
            if (!resp.isSuccessful) throw IllegalStateException("上传失败：HTTP ${resp.code}")
        }
        "已上传备份到 WebDAV（${json.toByteArray().size / 1024} KB）"
    }

    fun downloadAndRestore(context: Context, url: String, user: String, pass: String): Result<String> = runCatching {
        val clean = checkConfigured(url)
        val req = request(target(clean), user, pass).get().build()
        val body = Http.streamClient.newCall(req).execute().use { resp ->
            if (resp.code == 401) throw IllegalStateException("WebDAV 账号或密码不正确（HTTP 401）")
            if (resp.code == 404) throw IllegalStateException("WebDAV 上没有找到 $FILE_NAME，请先上传一次备份")
            if (!resp.isSuccessful) throw IllegalStateException("下载失败：HTTP ${resp.code}")
            resp.body?.string().orEmpty()
        }
        val count = ConfigBackup.importJson(context, body).getOrThrow()
        "已从 WebDAV 恢复：导入 $count 项"
    }

    fun currentUrl(context: Context): String = Prefs.webDavUrl(context)
    fun currentUser(context: Context): String = Prefs.webDavUser(context)
    fun currentPassword(context: Context): String = Prefs.webDavPassword(context)
}
