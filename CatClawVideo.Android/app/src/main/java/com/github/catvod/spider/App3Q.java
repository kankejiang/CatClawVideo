package com.github.catvod.spider;

import android.content.Context;
import android.text.TextUtils;

import com.github.catvod.crawler.Spider;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.HashMap;
import java.util.Map;
import java.util.regex.Pattern;

import okhttp3.MediaType;
import okhttp3.Request;
import okhttp3.RequestBody;
import okhttp3.Response;

/**
 * 「马猴 • APP」内置爬虫（sun.json 的 csp_App3Q）。
 *
 * <p>该源不在公共 spider.jar 中，旧 App API 已迁移到网页端。这里直接按当前
 * skykb.com 前端的签名与 protobuf 协议访问：首页/筛选/搜索/详情用 JSON，
 * playerContent 先向 /api.php/web/decode/url POST protobuf，再解析返回的直链。</p>
 */
public class App3Q extends Spider {
    private static final String BASE = "https://skykb.com";
    private static final String APP_ID = "cde75dbd61ce274e07e8ce29";
    private static final String FINGER = "505a0e62069a061e07698eb4b6327d88";
    private static final String SECRET = "9b1fccddb6f8e1b385de7e6e736e050144a7f3a208130fff";
    private static final String UA =
            "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";
    private static final Pattern DIRECT_MEDIA = Pattern.compile(
            "^https?://.*\\.(m3u8|mp4|flv|mkv|mov|avi)(\\?.*)?$", Pattern.CASE_INSENSITIVE);
    private static final SecureRandom RANDOM = new SecureRandom();

    private String host = BASE;

    @Override
    public void init(Context context, String extend) {
        super.init(context, extend);
        host = BASE;
    }

    private static final class Auth {
        final String time;
        final String nonce;
        final String sign;

        Auth(String time, String nonce, String sign) {
            this.time = time;
            this.nonce = nonce;
            this.sign = sign;
        }
    }

    private static String hex(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) sb.append(String.format("%02x", b & 0xff));
        return sb.toString();
    }

    private static Auth auth() {
        String time = String.valueOf(System.currentTimeMillis());
        byte[] nonceBytes = new byte[16];
        RANDOM.nextBytes(nonceBytes);
        String nonce = hex(nonceBytes);
        String payload = "finger=" + FINGER + "&id=" + APP_ID + "&nonce=" + nonce +
                "&sk=" + SECRET + "&time=" + time + "&v=1";
        try {
            MessageDigest sha = MessageDigest.getInstance("SHA-256");
            String sign = hex(sha.digest(payload.getBytes(StandardCharsets.UTF_8))).toUpperCase();
            return new Auth(time, nonce, sign);
        } catch (Throwable t) {
            throw new IllegalStateException("App3Q sign failed", t);
        }
    }

    private static Request.Builder signed(String url, Auth auth, String accept, boolean protobuf) {
        Request.Builder builder = new Request.Builder()
                .url(url)
                .header("Accept", accept)
                .header("User-Agent", UA)
                .header("x-platform", "web")
                .header("X-Client", "YOUR_PUBLIC_CLIENT_ID")
                .header("x-aid", APP_ID)
                .header("x-ave", "1")
                .header("x-time", auth.time)
                .header("x-nonc", auth.nonce)
                .header("x-sign", auth.sign);
        if (protobuf) builder.header("Content-Type", "application/x-protobuf");
        return builder;
    }

    private static String enc(String value) {
        try {
            return URLEncoder.encode(value == null ? "" : value, "UTF-8");
        } catch (Throwable ignored) {
            return value == null ? "" : value;
        }
    }

    private static String buildUrl(String base, String path, Map<String, String> params) {
        StringBuilder url = new StringBuilder(base).append(path);
        boolean first = true;
        if (params != null) {
            for (Map.Entry<String, String> e : params.entrySet()) {
                if (e.getKey() == null || e.getValue() == null || e.getValue().trim().isEmpty()) continue;
                url.append(first ? '?' : '&').append(enc(e.getKey())).append('=').append(enc(e.getValue()));
                first = false;
            }
        }
        return url.toString();
    }

    private String fetchText(String url) {
        try {
            Request request = signed(url, auth(), "application/json", false).get().build();
            try (Response response = client().newCall(request).execute()) {
                if (!response.isSuccessful() || response.body() == null) {
                    System.err.println("App3Q HTTP " + response.code() + " " + url);
                    return "";
                }
                return response.body().string();
            }
        } catch (Throwable t) {
            System.err.println("App3Q request failed: " + url + " -> " + t);
            return "";
        }
    }

    private JSONObject getData(String path, Map<String, String> params) {
        String text = fetchText(buildUrl(host, path, params));
        if (text.isEmpty()) return null;
        try {
            JSONObject root = new JSONObject(text);
            if (root.optInt("code", 0) != 200) {
                System.err.println("App3Q API error " + root.optInt("code") + ": " + root.optString("msg"));
                return null;
            }
            return root;
        } catch (Throwable t) {
            System.err.println("App3Q non-JSON response for " + path);
            return null;
        }
    }

    private static JSONArray normalize(JSONArray source) {
        JSONArray out = new JSONArray();
        if (source == null) return out;
        for (int i = 0; i < source.length(); i++) {
            JSONObject item = source.optJSONObject(i);
            if (item == null) continue;
            String id = item.optString("vod_id", "");
            String name = item.optString("vod_name", "");
            if (id.isEmpty() && name.isEmpty()) continue;
            if (id.isEmpty()) id = name;
            if (name.isEmpty()) name = id;
            try {
                JSONObject copy = new JSONObject(item.toString());
                copy.put("vod_id", id).put("vod_name", name)
                        .put("vod_pic", item.optString("vod_pic", ""))
                        .put("vod_remarks", item.optString("vod_remarks", ""));
                out.put(copy);
            } catch (Throwable ignored) {
            }
        }
        return out;
    }

    @Override
    public String homeContent(boolean filter) {
        try {
            JSONObject root = getData("/api.php/web/index/home", null);
            JSONObject data = root == null ? null : root.optJSONObject("data");
            if (data == null) return "";
            JSONArray classes = new JSONArray();
            JSONArray categories = data.optJSONArray("categories");
            if (categories != null) {
                for (int i = 0; i < categories.length(); i++) {
                    JSONObject c = categories.optJSONObject(i);
                    if (c == null) continue;
                    String name = c.optString("type_name", "");
                    String id = c.optString("type_id", "");
                    if (id.isEmpty()) id = name;
                    if (name.isEmpty()) name = id;
                    if (id.isEmpty()) continue;
                    classes.put(new JSONObject().put("type_id", id).put("type_name", name));
                }
            }
            JSONArray list = normalize(data.optJSONArray("recommend"));
            if (list.length() == 0 && categories != null) {
                for (int i = 0; i < categories.length(); i++) {
                    JSONObject c = categories.optJSONObject(i);
                    JSONArray videos = c == null ? null : normalize(c.optJSONArray("videos"));
                    if (videos == null) continue;
                    for (int j = 0; j < videos.length(); j++) list.put(videos.get(j));
                }
            }
            return new JSONObject().put("class", classes).put("list", list).toString();
        } catch (Throwable t) {
            System.err.println("App3Q home failed: " + t);
            return "";
        }
    }

    @Override
    public String homeVideoContent() {
        try {
            JSONObject root = getData("/api.php/web/index/home", null);
            JSONObject data = root == null ? null : root.optJSONObject("data");
            if (data == null) return "";
            JSONArray list = normalize(data.optJSONArray("recommend"));
            return new JSONObject().put("list", list).toString();
        } catch (Throwable t) {
            return "";
        }
    }

    @Override
    public String categoryContent(String tid, String pg, boolean filter, HashMap<String, String> extend) {
        try {
            String page = TextUtils.isEmpty(pg) ? "1" : pg.trim();
            Map<String, String> params = new HashMap<>();
            if (!TextUtils.isEmpty(tid)) {
                if (tid.trim().matches("\\d+")) params.put("type_id", tid.trim());
                else params.put("type_name", tid.trim());
            }
            params.put("page", page);
            String sort = extend == null ? null : extend.get("sort");
            params.put("sort", TextUtils.isEmpty(sort) ? "hits" : sort.trim());
            if (extend != null) {
                for (String key : new String[]{"class", "area", "year", "lang"}) {
                    String v = extend.get(key);
                    if (!TextUtils.isEmpty(v)) params.put(key, v.trim());
                }
            }
            JSONObject root = getData("/api.php/web/filter/vod", params);
            if (root == null) return "";
            JSONArray list = normalize(root.optJSONArray("data"));
            int pageNo = 1;
            try { pageNo = Integer.parseInt(page); } catch (Throwable ignored) {}
            int pageCount = root.optInt("pageCount", 0);
            return new JSONObject()
                    .put("list", list)
                    .put("page", pageNo)
                    .put("pagecount", pageCount)
                    .put("total", root.optInt("total", list.length()))
                    .toString();
        } catch (Throwable t) {
            System.err.println("App3Q category failed: " + t);
            return "";
        }
    }

    @Override
    public String searchContent(String key, boolean quick) {
        return searchContent(key, quick, "1");
    }

    @Override
    public String searchContent(String key, boolean quick, String pg) {
        try {
            if (TextUtils.isEmpty(key)) return "";
            String page = TextUtils.isEmpty(pg) ? "1" : pg.trim();
            Map<String, String> params = new HashMap<>();
            params.put("wd", key);
            params.put("page", page);
            params.put("limit", "15");
            JSONObject root = getData("/api.php/web/search/index", params);
            if (root == null) return "";
            JSONArray list = normalize(root.optJSONArray("data"));
            return new JSONObject().put("list", list).toString();
        } catch (Throwable t) {
            System.err.println("App3Q search failed: " + t);
            return "";
        }
    }

    @Override
    public String detailContent(java.util.List<String> ids) {
        try {
            if (ids == null || ids.isEmpty()) return "";
            String vodId = ids.get(0);
            Map<String, String> params = new HashMap<>();
            params.put("vod_id", vodId);
            JSONObject root = getData("/api.php/web/vod/get_detail", params);
            JSONArray data = root == null ? null : root.optJSONArray("data");
            if (data == null || data.length() == 0) return "";
            JSONObject raw = data.optJSONObject(0);
            if (raw == null) return "";
            String name = raw.optString("vod_name", "");
            JSONArray players = root.optJSONArray("vodplayer");
            Map<String, String> aliases = new HashMap<>();
            if (players != null) {
                for (int i = 0; i < players.length(); i++) {
                    JSONObject p = players.optJSONObject(i);
                    if (p == null) continue;
                    String from = p.optString("from", "");
                    if (from.isEmpty()) continue;
                    String show = p.optString("show", "");
                    aliases.put(from, show.isEmpty() ? from : show);
                }
            }
            String rawFrom = raw.optString("vod_play_from", "");
            String rawUrl = raw.optString("vod_play_url", "");
            String[] froms = rawFrom.isEmpty() ? new String[0] : rawFrom.split("\\$\\$\\$", -1);
            String[] groups = rawUrl.isEmpty() ? new String[0] : rawUrl.split("\\$\\$\\$", -1);

            StringBuilder playFrom = new StringBuilder();
            for (String from : froms) {
                if (from.isEmpty()) continue;
                if (playFrom.length() > 0) playFrom.append("$$$");
                String alias = aliases.get(from);
                playFrom.append(alias == null || alias.trim().isEmpty() ? from : alias.trim());
            }
            StringBuilder playUrl = new StringBuilder();
            for (int i = 0; i < groups.length; i++) {
                String group = groups[i];
                if (group == null || group.trim().isEmpty()) continue;
                String source = i < froms.length ? froms[i] : "";
                StringBuilder block = new StringBuilder();
                for (String episode : group.split("#", -1)) {
                    int split = episode.indexOf('$');
                    if (split <= 0 || split >= episode.length() - 1) continue;
                    String title = episode.substring(0, split).trim();
                    String url = episode.substring(split + 1).trim();
                    if (title.isEmpty() || url.isEmpty()) continue;
                    String digits = title.replaceAll("\\D+", "");
                    if (digits.isEmpty()) digits = "1";
                    if (block.length() > 0) block.append('#');
                    block.append(title).append('$').append(url).append('@').append(source)
                            .append('@').append(name).append('@').append(digits);
                }
                if (block.length() == 0) continue;
                if (playUrl.length() > 0) playUrl.append("$$$");
                playUrl.append(block);
            }
            JSONObject out = new JSONObject(raw.toString());
            out.put("vod_id", vodId);
            out.put("vod_name", name);
            out.put("vod_pic", raw.optString("vod_pic", ""));
            out.put("vod_remarks", raw.optString("vod_remarks", ""));
            out.put("vod_content", raw.optString("vod_content", "").trim());
            out.put("vod_play_from", playFrom.toString());
            out.put("vod_play_url", playUrl.toString());
            return new JSONObject().put("list", new JSONArray().put(out)).toString();
        } catch (Throwable t) {
            System.err.println("App3Q detail failed: " + t);
            return "";
        }
    }

    private String parseDecodedUrl(byte[] data) {
        try {
            int pos = 0;
            while (pos < data.length) {
                long key = readVarint(data, pos);
                pos += varintLength(data, pos);
                int field = (int) (key >>> 3);
                int wire = (int) (key & 7);
                if (wire == 0) {
                    readVarint(data, pos);
                    pos += varintLength(data, pos);
                } else if (wire == 2) {
                    int len = (int) readVarint(data, pos);
                    pos += varintLength(data, pos);
                    if (pos + len > data.length) break;
                    if (field == 3) {
                        return new String(data, pos, len, StandardCharsets.UTF_8);
                    }
                    pos += len;
                } else if (wire == 1) {
                    pos += 8;
                } else if (wire == 5) {
                    pos += 4;
                } else {
                    break;
                }
            }
        } catch (Throwable t) {
            System.err.println("App3Q decode protobuf failed: " + t);
        }
        return "";
    }

    private static int varintLength(byte[] data, int pos) {
        int start = pos;
        while (pos < data.length && (data[pos] & 0x80) != 0) pos++;
        return Math.min(data.length, pos + 1) - start;
    }

    private static long readVarint(byte[] data, int pos) {
        long value = 0;
        int shift = 0;
        while (pos < data.length && shift < 64) {
            int b = data[pos++] & 0xff;
            value |= (long) (b & 0x7f) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        return value;
    }

    private static byte[] varint(long value) {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        long v = value;
        while ((v & ~0x7fL) != 0) {
            out.write((int) ((v & 0x7f) | 0x80));
            v >>>= 7;
        }
        out.write((int) v);
        return out.toByteArray();
    }

    private static void pbString(ByteArrayOutputStream out, int field, String value) {
        byte[] bytes = (value == null ? "" : value).getBytes(StandardCharsets.UTF_8);
        byte[] tag = varint((field << 3) | 2);
        byte[] len = varint(bytes.length);
        out.write(tag, 0, tag.length);
        out.write(len, 0, len.length);
        out.write(bytes, 0, bytes.length);
    }

    private static void pbLong(ByteArrayOutputStream out, int field, long value) {
        byte[] tag = varint(field << 3);
        byte[] val = varint(value);
        out.write(tag, 0, tag.length);
        out.write(val, 0, val.length);
    }

    private String decodeUrl(String target, String source) {
        try {
            Auth auth = auth();
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            pbString(body, 1, target);
            if (!TextUtils.isEmpty(source)) pbString(body, 2, source);
            pbLong(body, 3, Long.parseLong(auth.time));
            pbString(body, 4, auth.nonce);
            pbString(body, 5, auth.sign);
            pbString(body, 6, APP_ID);
            pbLong(body, 7, 1);
            RequestBody requestBody = RequestBody.create(
                    MediaType.parse("application/x-protobuf"), body.toByteArray());
            Request request = signed(host + "/api.php/web/decode/url", auth,
                    "application/x-protobuf", true).post(requestBody).build();
            try (Response response = client().newCall(request).execute()) {
                if (!response.isSuccessful() || response.body() == null) {
                    System.err.println("App3Q decode HTTP " + response.code());
                    return "";
                }
                return parseDecodedUrl(response.body().bytes());
            }
        } catch (Throwable t) {
            System.err.println("App3Q decode failed: " + t);
            return "";
        }
    }

    private static String playerJson(String url, boolean parse) {
        try {
            JSONObject headers = new JSONObject()
                    .put("User-Agent", UA)
                    .put("Referer", BASE + "/");
            return new JSONObject()
                    .put("parse", parse ? 1 : 0)
                    .put("jx", 0)
                    .put("url", url)
                    .put("header", headers)
                    .toString();
        } catch (Throwable t) {
            return "";
        }
    }

    @Override
    public String playerContent(String flag, String id, java.util.List<String> vipFlags) {
        try {
            String encoded = id == null ? "" : id;
            String target = encoded;
            String source = flag == null ? "" : flag;
            int at = encoded.indexOf('@');
            if (at >= 0) {
                target = encoded.substring(0, at).trim();
                String rest = encoded.substring(at + 1);
                int next = rest.indexOf('@');
                source = (next >= 0 ? rest.substring(0, next) : rest).trim();
            }
            if (target.isEmpty()) return "";
            if (DIRECT_MEDIA.matcher(target).matches()) {
                return playerJson(target, false);
            }
            String decoded = decodeUrl(target, source);
            if (decoded.isEmpty()) {
                System.err.println("App3Q decode returned no URL for flag=" + source);
                return "";
            }
            return playerJson(decoded, !DIRECT_MEDIA.matcher(decoded).matches());
        } catch (Throwable t) {
            System.err.println("App3Q player failed: " + t);
            return "";
        }
    }
}
