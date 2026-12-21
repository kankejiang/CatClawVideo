package com.github.catvod.spider;

import android.content.Context;
import android.text.TextUtils;

import com.github.catvod.crawler.Spider;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.URLEncoder;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;

import okhttp3.Headers;
import okhttp3.Request;
import okhttp3.Response;

/**
 * 「快映 • APP」内置爬虫（sun.json 的 csp_AppFox）。
 *
 * <p>该源不在公共 spider.jar 中。ext 可为接口域名，也可为返回
 * <code>{"apiDomain":"https://..."}</code> 的引导 JSON（sun.json 即后者）。
 * 接口路径与 TVBox 上可用的 AppFox 协议保持一致。</p>
 */
public class AppFox extends Spider {
    private static final String UA =
            "Mozilla/5.0 (Linux; Android 12; SM-S9080 Build/V417IR; wv) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Version/4.0 Chrome/101.0.4951.61 Safari/537.36";
    private static final Pattern BASE_HOST = Pattern.compile(
            "^https?://[a-zA-Z0-9-]+(\\.[a-zA-Z0-9-]+)*(?::\\d+)?/?$", Pattern.CASE_INSENSITIVE);
    private static final Pattern DIRECT_MEDIA = Pattern.compile(
            "^https?://.*\\.(m3u8|mp4|flv|mkv)(\\?.*)?$", Pattern.CASE_INSENSITIVE);

    private String ext = "";
    private String host = "";
    private String froms = "";
    private JSONObject customParses = new JSONObject();
    private int customFirst = 0;
    private final Map<String, String> configParses = new LinkedHashMap<>();
    private final Map<String, JSONObject> detailCache = new LinkedHashMap<>();

    @Override
    public void init(Context context, String extend) {
        super.init(context, extend);
        ext = extend == null ? "" : extend.trim();
        host = "";
        froms = "";
        customParses = new JSONObject();
        customFirst = 0;
        configParses.clear();
        detailCache.clear();
    }

    private Headers headers() {
        return new Headers.Builder()
                .add("User-Agent", UA)
                .add("Connection", "Keep-Alive")
                .add("Accept-Language", "zh-CN,zh;q=0.8")
                .add("Cache-Control", "no-cache")
                .build();
    }

    private String getText(String url) {
        try {
            Request request = new Request.Builder().url(url).headers(headers()).build();
            try (Response response = client().newCall(request).execute()) {
                if (!response.isSuccessful() || response.body() == null) {
                    return "";
                }
                return response.body().string();
            }
        } catch (Throwable t) {
            System.err.println("AppFox request failed: " + url + " -> " + t);
            return "";
        }
    }

    private JSONObject getJson(String url) {
        String text = getText(url);
        if (text.isEmpty()) return null;
        try {
            return new JSONObject(text);
        } catch (Throwable t) {
            System.err.println("AppFox non-JSON response: " + url);
            return null;
        }
    }

    private boolean ensureHost() {
        if (!host.isEmpty()) return true;
        if (ext.isEmpty()) return false;
        try {
            String candidate;
            if (ext.startsWith("http")) {
                candidate = ext;
            } else {
                JSONObject object = new JSONObject(ext);
                candidate = object.optString("host", "");
                froms = object.optString("from", "");
                customParses = object.optJSONObject("parse");
                if (customParses == null) customParses = new JSONObject();
                customFirst = object.optInt("custom_first", 0);
                if (candidate.isEmpty() && object.has("parse")) {
                    customParses = object.optJSONObject("parse") == null
                            ? new JSONObject() : object.optJSONObject("parse");
                }
            }
            if (!BASE_HOST.matcher(candidate).matches()) {
                JSONObject bootstrap = getJson(candidate);
                candidate = bootstrap == null ? "" : bootstrap.optString("apiDomain", "");
            }
            while (candidate.endsWith("/")) candidate = candidate.substring(0, candidate.length() - 1);
            host = candidate;
            return !host.isEmpty();
        } catch (Throwable t) {
            System.err.println("AppFox init failed: " + t);
            return false;
        }
    }

    private static String enc(String value) {
        try {
            return URLEncoder.encode(value == null ? "" : value, "UTF-8");
        } catch (Throwable ignored) {
            return value == null ? "" : value;
        }
    }

    private static JSONArray objects(JSONArray source) {
        JSONArray out = new JSONArray();
        if (source == null) return out;
        for (int i = 0; i < source.length(); i++) {
            JSONObject o = source.optJSONObject(i);
            if (o != null) out.put(o);
        }
        return out;
    }

    @Override
    public String homeContent(boolean filter) {
        try {
            if (!ensureHost()) return "";
            JSONObject root = getJson(host + "/api.php/Appfox/init");
            JSONObject data = root == null ? null : root.optJSONObject("data");
            if (data == null) return "";
            JSONArray classes = new JSONArray();
            JSONArray types = data.optJSONArray("type_list");
            if (types != null) {
                for (int i = 0; i < types.length(); i++) {
                    JSONObject t = types.optJSONObject(i);
                    if (t == null) continue;
                    String id = t.optString("type_id", "");
                    String name = t.optString("type_name", "");
                    if (id.isEmpty() || name.isEmpty()) continue;
                    classes.put(new JSONObject().put("type_id", id).put("type_name", name));
                }
            }
            JSONObject out = new JSONObject();
            out.put("class", classes);
            return out.toString();
        } catch (Throwable t) {
            System.err.println("AppFox home failed: " + t);
            return "";
        }
    }

    @Override
    public String homeVideoContent() {
        try {
            if (!ensureHost()) return "";
            JSONObject root = getJson(host + "/api.php/Appfox/index");
            JSONArray items = new JSONArray();
            JSONArray data = root == null ? null : root.optJSONArray("data");
            if (data != null) {
                for (int i = 0; i < data.length(); i++) {
                    JSONObject section = data.optJSONObject(i);
                    if (section == null) continue;
                    JSONArray banners = section.optJSONArray("banner");
                    if (banners != null) {
                        for (int j = 0; j < banners.length(); j++) {
                            JSONObject item = banners.optJSONObject(j);
                            if (item != null) items.put(item);
                        }
                    }
                    JSONArray categories = section.optJSONArray("categories");
                    if (categories != null) {
                        for (int j = 0; j < categories.length(); j++) {
                            JSONObject category = categories.optJSONObject(j);
                            JSONArray videos = category == null ? null : category.optJSONArray("videos");
                            if (videos == null) continue;
                            for (int k = 0; k < videos.length(); k++) {
                                JSONObject item = videos.optJSONObject(k);
                                if (item != null) items.put(item);
                            }
                        }
                    }
                }
            }
            return new JSONObject().put("list", items).toString();
        } catch (Throwable t) {
            System.err.println("AppFox home video failed: " + t);
            return "";
        }
    }

    @Override
    public String categoryContent(String tid, String pg, boolean filter, HashMap<String, String> extend) {
        try {
            if (!ensureHost()) return "";
            String page = TextUtils.isEmpty(pg) ? "1" : pg;
            String url = host + "/api.php/Appfox/vodList?type_id=" + enc(tid) +
                    "&class=" + enc(value(extend, "class", "全部")) +
                    "&area=" + enc(value(extend, "area", "全部")) +
                    "&lang=" + enc(value(extend, "lang", "全部")) +
                    "&year=" + enc(value(extend, "year", "全部")) +
                    "&sort=" + enc(value(extend, "sort", "最新")) + "&page=" + enc(page);
            JSONObject root = getJson(url);
            JSONObject data = root == null ? null : root.optJSONObject("data");
            JSONArray list = data == null ? new JSONArray() : objects(data.optJSONArray("recommend_list"));
            JSONObject out = new JSONObject();
            out.put("list", list);
            out.put("page", parseInt(page));
            return out.toString();
        } catch (Throwable t) {
            System.err.println("AppFox category failed: " + t);
            return "";
        }
    }

    private static String value(HashMap<String, String> map, String key, String fallback) {
        String v = map == null ? null : map.get(key);
        return v == null || v.trim().isEmpty() ? fallback : v.trim();
    }

    private static int parseInt(String value) {
        try {
            return Integer.parseInt(value.trim());
        } catch (Throwable ignored) {
            return 1;
        }
    }

    private JSONArray cacheSearch(JSONArray list) {
        detailCache.clear();
        if (list == null) return new JSONArray();
        for (int i = 0; i < list.length(); i++) {
            JSONObject o = list.optJSONObject(i);
            if (o != null) detailCache.put(o.optString("vod_id"), o);
        }
        return list;
    }

    @Override
    public String searchContent(String key, boolean quick) {
        return searchContent(key, quick, "1");
    }

    @Override
    public String searchContent(String key, boolean quick, String pg) {
        try {
            if (!ensureHost() || TextUtils.isEmpty(key)) return "";
            String url = host + "/api.php/Appfox/vod?ac=detail&wd=" + enc(key);
            if (!TextUtils.isEmpty(froms)) url += "&from=" + enc(froms);
            JSONObject root = getJson(url);
            if (root == null) return "";
            JSONArray list = root.optJSONArray("list");
            if (list == null) {
                list = new JSONArray();
                root.put("list", list);
            }
            cacheSearch(list);
            return root.toString();
        } catch (Throwable t) {
            System.err.println("AppFox search failed: " + t);
            return "";
        }
    }

    @Override
    public String detailContent(List<String> ids) {
        try {
            if (!ensureHost() || ids == null || ids.isEmpty()) return "";
            String id = ids.get(0);
            JSONObject video = detailCache.get(id);
            if (video == null) {
                JSONObject root = getJson(host + "/api.php/Appfox/vod?ac=detail&ids=" + enc(id));
                JSONArray list = root == null ? null : root.optJSONArray("list");
                if (list != null && list.length() > 0) video = list.optJSONObject(0);
            }
            if (video == null) return "";
            JSONObject out = new JSONObject(video.toString());

            JSONObject config = getJson(host + "/api.php/Appfox/config");
            JSONObject cfg = config == null ? null : config.optJSONObject("data");
            Map<String, JSONObject> players = new HashMap<>();
            if (cfg != null) {
                JSONArray playerList = cfg.optJSONArray("playerList");
                if (playerList != null) {
                    for (int i = 0; i < playerList.length(); i++) {
                        JSONObject p = playerList.optJSONObject(i);
                        if (p != null) players.put(p.optString("playerCode"), p);
                    }
                }
                configParses.clear();
                JSONArray jiexi = cfg.optJSONArray("jiexiDataList");
                if (jiexi != null) {
                    for (int i = 0; i < jiexi.length(); i++) {
                        JSONObject p = jiexi.optJSONObject(i);
                        if (p == null) continue;
                        String u = p.optString("url", "");
                        if (u.startsWith("http")) configParses.put(p.optString("playerCode"), u);
                    }
                }
            }
            String rawFrom = out.optString("vod_play_from", "");
            String rawUrls = out.optString("vod_play_url", "");
            String[] fromsArr = rawFrom.isEmpty() ? new String[0] : rawFrom.split("\\$\\$\\$", -1);
            String[] urlsArr = rawUrls.isEmpty() ? new String[0] : rawUrls.split("\\$\\$\\$", -1);
            StringBuilder newFroms = new StringBuilder();
            StringBuilder newUrls = new StringBuilder();
            for (int i = 0; i < fromsArr.length; i++) {
                String code = fromsArr[i];
                JSONObject p = players.get(code);
                String display = code;
                if (p != null) {
                    String playerName = p.optString("playerName", "");
                    if (!playerName.isEmpty() && !playerName.equals(code)) {
                        display = playerName + "\u2005(" + code + ")";
                    }
                }
                if (newFroms.length() > 0) newFroms.append("$$$");
                newFroms.append(display);
                if (i < urlsArr.length) {
                    String[] episodes = urlsArr[i].split("#", -1);
                    StringBuilder block = new StringBuilder();
                    for (String episode : episodes) {
                        if (episode.trim().isEmpty()) continue;
                        int dollar = episode.indexOf('$');
                        if (block.length() > 0) block.append("#");
                        if (dollar > 0 && dollar < episode.length() - 1) {
                            block.append(episode, 0, dollar + 1).append(code).append('@').append(episode.substring(dollar + 1));
                        } else {
                            block.append(episode);
                        }
                    }
                    if (newUrls.length() > 0) newUrls.append("$$$");
                    newUrls.append(block);
                }
            }
            out.put("vod_play_from", newFroms.toString());
            out.put("vod_play_url", newUrls.toString());
            return new JSONObject().put("list", new JSONArray().put(out)).toString();
        } catch (Throwable t) {
            System.err.println("AppFox detail failed: " + t);
            return "";
        }
    }

    @Override
    public String playerContent(String flag, String id, List<String> vipFlags) {
        String url = id == null ? "" : id;
        int jx = 0, parse = 0;
        try {
            String code = flag == null ? "" : flag;
            int at = url.indexOf('@');
            if (at > 0) {
                code = url.substring(0, at);
                url = url.substring(at + 1);
            }
            if (!DIRECT_MEDIA.matcher(url).matches()) {
                List<Map<String, Object>> groups = new ArrayList<>();
                Map<String, Object> custom = new HashMap<>();
                if (customParses != null) {
                    JSONArray names = customParses.names();
                    if (names != null) {
                        for (int i = 0; i < names.length(); i++) {
                            String n = names.optString(i);
                            custom.put(n, customParses.opt(n));
                        }
                    }
                }
                Map<String, Object> builtin = new HashMap<>();
                builtin.putAll(configParses);
                if (customFirst == 1) {
                    groups.add(custom);
                    groups.add(builtin);
                } else {
                    groups.add(builtin);
                    groups.add(custom);
                }
                boolean resolved = false;
                for (Map<String, Object> group : groups) {
                    for (Map.Entry<String, Object> entry : group.entrySet()) {
                        if (!code.contains(entry.getKey())) continue;
                        Object parserValue = entry.getValue();
                        List<String> parsers = new ArrayList<>();
                        if (parserValue instanceof JSONArray) {
                            JSONArray arr = (JSONArray) parserValue;
                            for (int i = 0; i < arr.length(); i++) parsers.add(arr.optString(i));
                        } else if (parserValue != null && parserValue != JSONObject.NULL) {
                            parsers.add(String.valueOf(parserValue));
                        }
                        for (String parser : parsers) {
                            if (parser == null || parser.isEmpty()) continue;
                            if (parser.startsWith("parse:")) {
                                url = parser.substring(6) + url;
                                parse = 1;
                                resolved = true;
                                break;
                            }
                            JSONObject response = getJson(parser + url);
                            String resolvedUrl = response == null ? "" : response.optString("url", "");
                            if (resolvedUrl.startsWith("http")) {
                                url = resolvedUrl;
                                resolved = true;
                                break;
                            }
                        }
                        if (resolved) break;
                    }
                    if (resolved) break;
                }
                if (!resolved && !DIRECT_MEDIA.matcher(url).matches()) {
                    jx = 1;
                    parse = 1;
                }
            }
        } catch (Throwable t) {
            System.err.println("AppFox player failed: " + t);
        }
        try {
            JSONObject headers = new JSONObject().put("User-Agent",
                    "Mozilla/5.0 (iPhone; CPU iPhone OS 13_2_3 like Mac OS X) AppleWebKit/605.1.15 " +
                            "(KHTML, like Gecko) Version/13.0.3 Mobile/15E148 Safari/604.1");
            return new JSONObject()
                    .put("jx", jx)
                    .put("parse", parse)
                    .put("url", url)
                    .put("header", headers)
                    .toString();
        } catch (Throwable t) {
            return "";
        }
    }
}
