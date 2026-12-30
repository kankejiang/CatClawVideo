package com.catclaw.video.data.subscription

import com.catclaw.video.data.model.VodSite
import com.google.gson.Gson
import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.google.gson.reflect.TypeToken
import java.io.File

/**
 * 一条本地 Python 爬虫脚本源。
 *
 * <p>和订阅分开保存：多个 Python 脚本可以同时启用，启用后的站点会并进当前站点列表，
 * 在首页/源配置里和订阅站点自由切换，不需要来回「使用」某条订阅。</p>
 */
data class PythonSource(
    /** 稳定 id，同时用于站点 key `local_py_<id>`（沿用旧版单站配置的 key 规则）。 */
    val id: String,
    val name: String,
    /** 应用私有目录里脚本副本的绝对路径。 */
    val scriptPath: String,
    val enabled: Boolean = true,
    val addedAt: Long = 0L,
) {
    val siteKey: String get() = "local_py_$id"
    val fileName: String get() = File(scriptPath).name
}

/** Python 脚本源列表的持久化与站点配置生成。 */
object PythonSourceStore {
    private const val FILE_NAME = "python-sources.json"
    private val gson = Gson()

    private fun storeFile(rootDir: File): File = File(rootDir, FILE_NAME)

    @Synchronized
    fun load(rootDir: File): List<PythonSource> {
        val file = storeFile(rootDir)
        if (!file.isFile) return emptyList()
        return runCatching {
            val type = object : TypeToken<List<PythonSource>>() {}.type
            val list: List<PythonSource>? = gson.fromJson(file.readText(Charsets.UTF_8), type)
            list.orEmpty().filter { it.id.isNotBlank() && it.scriptPath.isNotBlank() }
        }.getOrDefault(emptyList())
    }

    @Synchronized
    fun save(rootDir: File, list: List<PythonSource>) {
        val file = storeFile(rootDir)
        val tmp = File(rootDir, "$FILE_NAME.tmp")
        tmp.writeText(gson.toJson(list), Charsets.UTF_8)
        if (!tmp.renameTo(file)) {
            file.writeText(gson.toJson(list), Charsets.UTF_8)
            tmp.delete()
        }
    }

    /** 新增或按同一脚本路径更新已有条目；新导入默认启用。 */
    @Synchronized
    fun add(rootDir: File, script: File, displayName: String): PythonSource {
        val id = LocalSubscriptionStore.sha256Hex(script.absolutePath.toByteArray()).take(10)
        val cleanName = displayName.trim().take(60).ifEmpty { script.nameWithoutExtension.take(60) }
        val list = load(rootDir).toMutableList()
        val index = list.indexOfFirst { it.id == id || File(it.scriptPath).absolutePath == script.absolutePath }
        val source = PythonSource(
            id = if (index >= 0) list[index].id else id,
            name = cleanName,
            scriptPath = script.absolutePath,
            enabled = true,
            addedAt = if (index >= 0) list[index].addedAt else System.currentTimeMillis(),
        )
        if (index >= 0) list[index] = source else list.add(source)
        save(rootDir, list)
        return source
    }

    /** 迁移旧版「单站配置订阅」时按原 key 保留 id，避免历史记录/选中站点失联。 */
    @Synchronized
    fun upsert(rootDir: File, source: PythonSource) {
        val list = load(rootDir).toMutableList()
        val index = list.indexOfFirst { it.id == source.id || it.scriptPath == source.scriptPath }
        if (index >= 0) {
            val old = list[index]
            list[index] = source.copy(
                id = old.id,
                enabled = source.enabled || old.enabled,
                addedAt = if (old.addedAt > 0) old.addedAt else source.addedAt,
            )
        } else {
            list.add(source)
        }
        save(rootDir, list)
    }

    @Synchronized
    fun setEnabled(rootDir: File, id: String, enabled: Boolean): List<PythonSource> {
        val list = load(rootDir).map { if (it.id == id) it.copy(enabled = enabled) else it }
        save(rootDir, list)
        return list
    }

    @Synchronized
    fun remove(rootDir: File, id: String): List<PythonSource> {
        val list = load(rootDir).filterNot { it.id == id }
        save(rootDir, list)
        return list
    }

    /** 生成和旧版本完全兼容的单站 TVBox 配置。 */
    fun buildConfig(source: PythonSource): String {
        val site = JsonObject().apply {
            addProperty("key", source.siteKey)
            addProperty("name", source.name)
            addProperty("type", 3)
            addProperty("api", LocalSubscriptionStore.toUrl(File(source.scriptPath)))
            addProperty("searchable", 1)
            addProperty("quickSearch", 1)
        }
        val sites = JsonArray().apply { add(site) }
        return JsonObject().apply { add("sites", sites) }.toString()
    }

    /** 把一条脚本源解析成可加入站点列表的 [VodSite]；脚本缺失时返回带不可用说明的站点。 */
    fun toSite(source: PythonSource): VodSite? {
        val parsed = TvBoxConfigParser.parse(
            buildConfig(source),
            subscriptionName = "Python 脚本",
            baseUrl = "",
            depth = 0,
            lineIndex = 0,
        ) as? TvBoxConfigParser.LoadResult.Sites ?: return null
        val site = parsed.sites.firstOrNull() ?: return null
        return if (File(source.scriptPath).isFile) {
            site
        } else {
            site.copy(statusNote = "Python 脚本文件不存在：${source.fileName}")
        }
    }
}
