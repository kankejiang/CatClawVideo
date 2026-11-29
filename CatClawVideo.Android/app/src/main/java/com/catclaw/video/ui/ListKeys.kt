package com.catclaw.video.ui

import com.catclaw.video.data.model.VodItem

/**
 * Lazy 列表展示前的去重兜底。
 *
 * <p>列表项的 key 统一是 `"sourceKey#id"`。TVBox 生态的站点经常在同一个列表里
 * 返回**重复条目**（同一个 `vod_id` 出现两次），Compose 的 Lazy 布局遇到重复 key
 * 会抛 `IllegalArgumentException: Key "…" was already used` 直接崩掉进程
 * （真机实测：「爱刷」站点必现）。</p>
 *
 * <p>解析层已按 id 去重，这里再加一道 UI 兜底，覆盖「缓存 + 新结果合并」
 * 这类跨来源的重复。</p>
 */
internal fun List<VodItem>.distinctBySourceKey(): List<VodItem> =
    distinctBy { "${it.sourceKey}#${it.id}" }
