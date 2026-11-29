package com.catclaw.video.data.push

import android.util.Base64
import fi.iki.elonen.NanoHTTPD
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.URLDecoder

/**
 * 局域网推送 + 远程控制服务（移植 TVBox `PushActivity` + `RemoteServer`）。
 *
 * <p>电视端开一个 HTTP 服务，手机扫码/输入地址后打开控制页：</p>
 * <ul>
 *   <li>推送视频直链 / 网页播放页；</li>
 *   <li>推送片名让电视立即搜索；</li>
 *   <li>远程换订阅、换直播源、换弹幕接口；</li>
 *   <li>查看当前播放进度（`/media`）。</li>
 * </ul>
 *
 * <p>兼容 TVBox RemoteServer 的接口形态：`GET /push/<编码地址>`、
 * `GET/POST /action?do=push|search|api|liveApi|danmuApi`。页面和接口只在内网可达，
 * 不做鉴权（与 TVBox 行为一致）。</p>
 */
object PushServer {

    /** 业务回调；由 AppContainer 实现，服务常驻时回调会随 Activity 重建替换。 */
    interface Listener {
        fun onPush(url: String, title: String)
        fun onSearch(keyword: String)
        fun onConfig(url: String)
        fun onLiveApi(url: String)
        fun onDanmuApi(url: String)

        /** 当前播放信息 JSON；未在播放返回 "{}"。 */
        fun mediaJson(): String
    }

    // 避开本地代理占用的 9978..9999（爬虫 /proxy 回调固定走那一段）
    private const val BASE_PORT = 19978
    private const val MAX_PORT = 19999

    @Volatile
    private var server: Handler? = null

    @Volatile
    private var currentPort: Int = 0

    val isRunning: Boolean get() = server != null

    /** 形如 http://192.168.1.10:19978/push；未启动时返回空串。 */
    val address: String
        get() {
            if (currentPort == 0) return ""
            return "http://${localIpv4() ?: "127.0.0.1"}:$currentPort/push"
        }

    @Synchronized
    fun start(listener: Listener): String? {
        // 服务常驻，Activity 重建后这里要换成新容器的回调
        server?.let {
            it.listener = listener
            return address
        }
        for (port in BASE_PORT..MAX_PORT) {
            val candidate = Handler(port, listener)
            try {
                candidate.start(NanoHTTPD.SOCKET_READ_TIMEOUT, true)
                server = candidate
                currentPort = port
                return address
            } catch (_: Throwable) {
                runCatching { candidate.stop() }
            }
        }
        return null
    }

    @Synchronized
    fun stop() {
        runCatching { server?.stop() }
        server = null
        currentPort = 0
    }

    private class Handler(
        port: Int,
        @Volatile var listener: Listener,
    ) : NanoHTTPD(port) {

        override fun serve(session: IHTTPSession): Response {
            val path = session.uri.trimEnd('/').ifEmpty { "/" }
            val params = readParams(session)

            // TVBox 同款：/push/<URL 编码或 b64: 前缀的地址>
            if (path.startsWith("/push/")) {
                var url = path.substring(6)
                url = if (url.startsWith("b64:")) {
                    runCatching {
                        String(
                            Base64.decode(
                                url.substring(4),
                                Base64.URL_SAFE or Base64.NO_WRAP or Base64.DEFAULT,
                            ),
                            Charsets.UTF_8,
                        )
                    }.getOrDefault("")
                } else {
                    runCatching { URLDecoder.decode(url, "UTF-8") }.getOrDefault(url)
                }
                if (url.isBlank()) {
                    return text(Response.Status.BAD_REQUEST, "缺少 url 参数")
                }
                listener.onPush(url, params["title"].orEmpty().trim())
                return text(Response.Status.OK, "ok")
            }

            return when (path) {
                "/", "/push", "/index.html" -> html()
                "/api/push" -> {
                    val url = params["url"].orEmpty().trim()
                    if (url.isEmpty()) {
                        text(Response.Status.BAD_REQUEST, "缺少 url 参数")
                    } else {
                        listener.onPush(url, params["title"].orEmpty().trim())
                        text(Response.Status.OK, "已推送到电视")
                    }
                }
                "/api/search" -> {
                    val keyword = (params["title"] ?: params["keyword"]).orEmpty().trim()
                    if (keyword.isEmpty()) {
                        text(Response.Status.BAD_REQUEST, "缺少 title 参数")
                    } else {
                        listener.onSearch(keyword)
                        text(Response.Status.OK, "已在电视上搜索「$keyword」")
                    }
                }
                "/action" -> handleAction(params)
                "/media" -> json(listener.mediaJson())
                "/api/status" -> json(
                    """{"app":"CatClawVideo","running":true,"push":true,"search":true,"action":true,"media":true}"""
                )
                else -> text(Response.Status.NOT_FOUND, "Not Found")
            }
        }

        /** 对齐 TVBox InputRequestProcess：do=search|api|liveApi|danmuApi|push|refresh。 */
        private fun handleAction(params: Map<String, String>): Response {
            when (params["do"].orEmpty()) {
                "search" -> listener.onSearch((params["word"] ?: params["title"]).orEmpty().trim())
                "api" -> listener.onConfig(params["url"].orEmpty().trim())
                "liveApi" -> listener.onLiveApi(params["url"].orEmpty().trim())
                "danmuApi" -> listener.onDanmuApi(params["url"].orEmpty().trim())
                "push" -> params["url"].orEmpty().trim()
                    .takeIf { it.isNotEmpty() }
                    ?.let { listener.onPush(it, params["title"].orEmpty().trim()) }
                "refresh" -> if (params["type"] == "danmaku") {
                    listener.onDanmuApi(params["path"].orEmpty().trim())
                }
            }
            return text(Response.Status.OK, "ok")
        }

        private fun readParams(session: IHTTPSession): Map<String, String> {
            if (session.method == Method.POST) {
                runCatching { session.parseBody(HashMap()) }
            }
            return session.parameters.mapValues { it.value.firstOrNull().orEmpty() }
        }

        private fun html(): Response = newFixedLengthResponse(
            Response.Status.OK,
            "text/html; charset=utf-8",
            PAGE,
        )

        private fun text(status: Response.Status, message: String): Response =
            newFixedLengthResponse(status, "text/plain; charset=utf-8", message)

        private fun json(body: String): Response =
            newFixedLengthResponse(Response.Status.OK, "application/json; charset=utf-8", body)
    }

    private fun localIpv4(): String? = runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .flatMap { it.inetAddresses.toList() }
            .filterIsInstance<Inet4Address>()
            .firstOrNull { !it.isLoopbackAddress && it.isSiteLocalAddress }
            ?.hostAddress
    }.getOrNull()

    private val PAGE = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>猫爪影视 · 手机推送</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  body { margin: 0; padding: 24px 18px 40px; background: #0b0b0f; color: #f5f5f7;
         font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif; }
  h1 { font-size: 24px; margin: 0 0 4px; }
  .sub { color: #8f8f9b; font-size: 13px; margin: 0 0 22px; }
  .card { background: #15151b; border: 1px solid #26262f; border-radius: 16px; padding: 16px; margin-bottom: 14px; }
  h2 { font-size: 15px; margin: 0 0 12px; color: #ff8a1f; }
  input { width: 100%; height: 44px; margin-bottom: 10px; padding: 0 12px; border-radius: 10px;
          border: 1px solid #33333d; background: #0f0f14; color: #f5f5f7; font-size: 15px; outline: none; }
  input:focus { border-color: #ff8a1f; }
  button { width: 100%; height: 44px; border: 0; border-radius: 10px; background: #ff8a1f;
           color: #14100a; font-size: 15px; font-weight: 700; }
  button:active { opacity: .85; }
  #msg { min-height: 20px; font-size: 13px; color: #9fe0a8; white-space: pre-wrap; }
  #media { color: #d8d8e0; font-size: 14px; line-height: 1.7; }
  #media .muted { color: #6f6f7b; }
  .tip { color: #6f6f7b; font-size: 12px; line-height: 1.6; margin-top: 16px; }
</style>
</head>
<body>
  <h1>猫爪影视</h1>
  <p class="sub">手机推片 / 搜索 / 远程换源</p>

  <div class="card">
    <h2>当前播放</h2>
    <div id="media" class="muted">读取中…</div>
  </div>

  <div class="card">
    <h2>推送视频</h2>
    <input id="title" placeholder="标题（可选）">
    <input id="url" placeholder="m3u8 / mp4 直链，或网页播放页地址">
    <button onclick="push()">推送到电视</button>
  </div>

  <div class="card">
    <h2>搜索片名</h2>
    <input id="kw" placeholder="输入片名，例如：凡人修仙传">
    <button onclick="search()">在电视上搜索</button>
  </div>

  <div class="card">
    <h2>远程换源</h2>
    <input id="apiUrl" placeholder="TVBox / 影视仓订阅地址">
    <button onclick="setApi()">切换订阅</button>
  </div>

  <div class="card">
    <h2>直播源 / 弹幕接口</h2>
    <input id="liveUrl" placeholder="M3U / M3U8 直播源地址">
    <button onclick="setLive()">切换直播源</button>
    <div style="height:10px"></div>
    <input id="danmuUrl" placeholder="弹幕接口地址（留空恢复默认）">
    <button onclick="setDanmu()">保存弹幕接口</button>
  </div>

  <p id="msg"></p>
  <p class="tip">手机和电视需要连接同一个 Wi-Fi。推送网页地址时电视会自动嗅探其中的视频直链；换订阅/直播源后电视会立即生效。</p>

<script>
async function send(path, data) {
  const msg = document.getElementById('msg');
  msg.textContent = '发送中…';
  try {
    const resp = await fetch(path, {
      method: 'POST',
      headers: {'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8'},
      body: new URLSearchParams(data)
    });
    msg.textContent = await resp.text();
  } catch (e) {
    msg.textContent = '发送失败：' + e;
  }
}
function push() {
  const url = document.getElementById('url').value.trim();
  if (!url) { document.getElementById('msg').textContent = '请先填写视频地址'; return; }
  send('/api/push', {url: url, title: document.getElementById('title').value.trim()});
}
function search() {
  const kw = document.getElementById('kw').value.trim();
  if (!kw) { document.getElementById('msg').textContent = '请先填写片名'; return; }
  send('/api/search', {title: kw});
}
function setApi() {
  const url = document.getElementById('apiUrl').value.trim();
  if (!url) { document.getElementById('msg').textContent = '请先填写订阅地址'; return; }
  send('/action', {do: 'api', url: url});
}
function setLive() {
  const url = document.getElementById('liveUrl').value.trim();
  if (!url) { document.getElementById('msg').textContent = '请先填写直播源地址'; return; }
  send('/action', {do: 'liveApi', url: url});
}
function setDanmu() {
  const url = document.getElementById('danmuUrl').value.trim();
  send('/action', {do: 'danmuApi', url: url});
}
function fmt(ms) {
  if (!ms || ms < 0) return '00:00';
  const s = Math.floor(ms / 1000);
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), ss = s % 60;
  const p = n => String(n).padStart(2, '0');
  return (h > 0 ? h + ':' : '') + p(m) + ':' + p(ss);
}
async function loadMedia() {
  const box = document.getElementById('media');
  try {
    const resp = await fetch('/media');
    const m = await resp.json();
    if (!m || !m.title) { box.className = 'muted'; box.textContent = '电视未在播放'; return; }
    const state = m.state === 3 ? '播放中' : m.state === 1 ? '缓冲中' : m.state === 2 ? '已暂停' : '已停止';
    box.className = '';
    box.innerHTML = '<b>' + m.title + '</b>' + (m.artist ? ' · ' + m.artist : '') + '<br>' +
      state + ' · ' + fmt(m.position) + ' / ' + fmt(m.duration) + ' · ' + (m.speed || 1) + 'x';
  } catch (e) {
    box.className = 'muted';
    box.textContent = '电视未在播放';
  }
}
setInterval(loadMedia, 2500);
loadMedia();
</script>
</body>
</html>
""".trimIndent()
}
