package com.catclaw.video.data.provider

import android.content.Context
import android.util.Log
import com.github.catvod.crawler.Spider
import org.json.JSONArray
import org.json.JSONObject
import java.util.HashMap

/** 将 TVBox Node bundle 的 HTTP JSON 路由包装成宿主 Spider 接口。 */
class NodeCatSpider(private val route: String) : Spider() {
    private var initialized = false

    @Synchronized
    override fun init(context: Context?, extend: String?) {
        if (initialized) return
        val ext = extend.orEmpty()
        try {
            NodeCatRuntime.invoke(route, "init", JSONObject().put("ext", ext).put("extend", ext))
        } catch (t: Throwable) {
            Log.w("CatClawNode", "猫源 $route /init 返回异常：${t.message}")
        }
        initialized = true
    }

    override fun homeContent(filter: Boolean): String =
        NodeCatRuntime.invoke(route, "home", JSONObject().put("filter", filter))

    override fun homeVideoContent(): String =
        try {
            NodeCatRuntime.invoke(route, "homeVod", JSONObject())
        } catch (_: Throwable) {
            ""
        }

    override fun categoryContent(
        tid: String,
        pg: String,
        filter: Boolean,
        extend: HashMap<String, String>,
    ): String {
        val filters = JSONObject()
        extend.forEach { (k, v) -> filters.put(k, v) }
        return NodeCatRuntime.invoke(
            route, "category",
            JSONObject()
                .put("id", tid)
                .put("page", pg)
                .put("filter", filter)
                .put("filters", filters),
        )
    }

    override fun detailContent(ids: List<String>): String =
        NodeCatRuntime.invoke(route, "detail", JSONObject().put("id", ids.firstOrNull().orEmpty()))

    override fun searchContent(key: String, quick: Boolean): String =
        searchContent(key, quick, "1")

    override fun searchContent(key: String, quick: Boolean, pg: String): String =
        NodeCatRuntime.invoke(
            route, "search",
            JSONObject().put("wd", key).put("quick", quick).put("page", pg),
        )

    override fun playerContent(flag: String, id: String, vipFlags: List<String>): String {
        val array = JSONArray()
        vipFlags.forEach { array.put(it) }
        return NodeCatRuntime.invoke(
            route, "play",
            JSONObject().put("flag", flag).put("id", id).put("flags", array),
        )
    }

    override fun action(action: String): String =
        NodeCatRuntime.invoke(route, "action", JSONObject().put("action", action))
}
