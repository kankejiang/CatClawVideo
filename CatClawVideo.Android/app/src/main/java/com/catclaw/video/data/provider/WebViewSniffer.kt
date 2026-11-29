package com.catclaw.video.data.provider

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.view.ViewGroup
import android.webkit.JavascriptInterface
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import com.catclaw.video.data.model.ParseRule
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray

/**
 * 网页解析（移植 TVBox `SuperParse` 的 WebView 嗅探部分 / type=0 规则）。
 *
 * <p>有些解析页必须执行 JS 才会挂载播放器，静态正则抓不到直链。这里用一个
 * 隐藏 WebView 同时打开多个解析 iframe：网络层拦截 m3u8/mp4 请求，
 * 每 700ms 再轮询一次 `<video>/<source>` 的 src，谁先出现用谁。</p>
 *
 * <p>WebView 必须挂到 Activity 上（离屏 WebView 在部分系统上不跑媒体加载），
 * 尺寸 1×1、透明度 0.01，对用户不可见。</p>
 */
object WebViewSniffer {

    private const val TIMEOUT_MS = 20_000L
    private const val JS_INTERFACE = "CatClawSniffer"

    private const val BROWSER_UA =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36"

    private val mutex = Mutex()

    /** 加载订阅里 type=0 的网页解析规则（多个 iframe 一起跑）。 */
    suspend fun sniff(context: Context, pageUrl: String, rules: List<ParseRule>): String? {
        val webRules = rules.filter { it.type == 0 && it.url.startsWith("http", ignoreCase = true) }
        if (webRules.isEmpty() || pageUrl.isBlank()) return null
        return run(context, baseUrl = pageUrl, html = buildIframePage(webRules, pageUrl))
    }

    /** `parse=1` 返回的网页地址：直接加载并嗅探。 */
    suspend fun sniffUrl(context: Context, url: String): String? {
        if (url.isBlank() || !url.startsWith("http", ignoreCase = true)) return null
        return run(context, baseUrl = url, html = null)
    }

    @SuppressLint("SetJavaScriptEnabled")
    private suspend fun run(context: Context, baseUrl: String, html: String?): String? =
        mutex.withLock {
            withContext(Dispatchers.Main) {
                val activity = context.findActivity() ?: return@withContext null
                val webView = runCatching { WebView(activity) }.getOrNull() ?: return@withContext null

                val result = CompletableDeferred<String?>()
                val handler = Handler(Looper.getMainLooper())
                var host: FrameLayout? = null

                fun finish(url: String?) {
                    if (!result.isCompleted) result.complete(url)
                }

                runCatching {
                    webView.setBackgroundColor(Color.TRANSPARENT)
                    webView.settings.apply {
                        javaScriptEnabled = true
                        domStorageEnabled = true
                        databaseEnabled = true
                        mediaPlaybackRequiresUserGesture = false
                        mixedContentMode = WebSettings.MIXED_CONTENT_ALWAYS_ALLOW
                        userAgentString = BROWSER_UA
                        useWideViewPort = true
                        loadWithOverviewMode = true
                    }
                }

                webView.addJavascriptInterface(object {
                    @JavascriptInterface
                    fun onUrls(json: String) {
                        firstMediaUrl(json)?.let { finish(it) }
                    }
                }, JS_INTERFACE)

                webView.webViewClient = object : WebViewClient() {
                    override fun shouldInterceptRequest(
                        view: WebView?,
                        request: WebResourceRequest?,
                    ): WebResourceResponse? {
                        val u = request?.url?.toString().orEmpty()
                        if (isMediaUrl(u) && u != baseUrl) finish(u)
                        return null
                    }

                    override fun onPageFinished(view: WebView?, url: String?) {
                        view?.evaluateJavascript(HOOK_JS, null)
                    }
                }

                // 挂到 Activity 装饰视图上：完全离屏的 WebView 可能不触发媒体请求
                runCatching {
                    val frame = FrameLayout(activity)
                    frame.addView(webView, FrameLayout.LayoutParams(1, 1))
                    frame.alpha = 0.01f
                    (activity.window.decorView as? ViewGroup)?.addView(
                        frame,
                        ViewGroup.LayoutParams(1, 1),
                    )
                    host = frame
                }

                if (html != null) {
                    webView.loadDataWithBaseURL(baseUrl, html, "text/html", "utf-8", null)
                } else {
                    webView.loadUrl(baseUrl)
                }

                // 主文档轮询（跨域 iframe 内部靠 shouldInterceptRequest 兜底）
                val poll = object : Runnable {
                    override fun run() {
                        if (result.isCompleted) return
                        webView.evaluateJavascript(POLL_JS) { value ->
                            firstMediaUrl(value)?.let { finish(it) }
                        }
                        handler.postDelayed(this, 700)
                    }
                }
                handler.postDelayed(poll, 1200)

                val deadline = Runnable { finish(null) }
                handler.postDelayed(deadline, TIMEOUT_MS)

                val found = try {
                    result.await()
                } finally {
                    handler.removeCallbacks(deadline)
                    handler.removeCallbacks(poll)
                    runCatching {
                        webView.stopLoading()
                        webView.removeJavascriptInterface(JS_INTERFACE)
                        webView.loadUrl("about:blank")
                    }
                    runCatching { (webView.parent as? ViewGroup)?.removeView(webView) }
                    runCatching { host?.let { h -> (h.parent as? ViewGroup)?.removeView(h) } }
                    runCatching { webView.destroy() }
                }
                found
            }
        }

    /** iframe 页：多个解析地址 + 同一个原始播放页（对齐 TVBox SuperParse）。 */
    private fun buildIframePage(rules: List<ParseRule>, pageUrl: String): String {
        val urls = rules.map { rule ->
            val target = if (rule.url.contains("{url}")) {
                rule.url.replace("{url}", pageUrl)
            } else {
                rule.url + pageUrl
            }
            target.replace("\\", "\\\\").replace("\"", "\\\"")
        }
        val array = urls.joinToString(",") { "\"$it\"" }
        return """
<!doctype html>
<html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"></head>
<body style="margin:0;background:#000">
<script>
var apis=[$array];
for (var i=0;i<apis.length;i++) {
  var f=document.createElement('iframe');
  f.src=apis[i];
  f.style.width='100%'; f.style.height='240px';
  f.allow='autoplay; fullscreen; encrypted-media';
  f.setAttribute('allowfullscreen','true');
  document.body.appendChild(f);
}
</script>
</body></html>
""".trimIndent()
    }

    private fun isMediaUrl(raw: String): Boolean {
        val u = raw.lowercase()
        if (!u.startsWith("http")) return false
        return u.contains(".m3u8") || u.contains(".mp4") ||
            u.contains(".flv") || u.contains(".mkv") || u.contains(".mpd")
    }

    /** 从 JS 返回值 / JSON 数组 / 文本里挑出第一个媒体地址。 */
    private fun firstMediaUrl(raw: String?): String? {
        if (raw.isNullOrBlank()) return null
        val text = raw.trim()
        val direct = text.trim('"')
        if (isMediaUrl(direct)) return direct
        if (text.startsWith("[")) {
            runCatching {
                val arr = JSONArray(text)
                for (i in 0 until arr.length()) {
                    val s = arr.optString(i, "")
                    if (isMediaUrl(s)) return s
                }
            }
        }
        Regex(
            """https?://[^\s"'<>\\]+?\.(?:m3u8|mp4|flv|mkv|mpd)(?:\?[^\s"'<>\\]*)?""",
            RegexOption.IGNORE_CASE,
        ).find(text)?.let { return it.value.replace("\\/", "/") }
        return null
    }

    private fun Context.findActivity(): Activity? {
        var ctx: Context = this
        while (ctx is ContextWrapper) {
            if (ctx is Activity) return ctx
            ctx = ctx.baseContext
        }
        return null
    }

    /** 页面加载完后挂钩 fetch/XHR，并持续上报 video/source 的 src。 */
    private const val HOOK_JS = """
(function(){
  if (window.__catclawHooked) return;
  window.__catclawHooked = true;
  function report(u){
    try { if (u && window.CatClawSniffer) window.CatClawSniffer.onUrls(JSON.stringify([String(u)])); } catch(e) {}
  }
  try {
    var of = window.fetch;
    if (of) {
      window.fetch = function(){
        try { report(arguments[0] && (arguments[0].url || arguments[0])); } catch(e) {}
        return of.apply(this, arguments);
      };
    }
  } catch(e) {}
  try {
    var oo = XMLHttpRequest.prototype.open;
    XMLHttpRequest.prototype.open = function(m, u){
      try { report(u); } catch(e) {}
      return oo.apply(this, arguments);
    };
  } catch(e) {}
  try {
    window.addEventListener('message', function(ev){
      try { report(ev && ev.data && (ev.data.url || ev.data)); } catch(e) {}
    }, false);
  } catch(e) {}
  setInterval(function(){
    try {
      var out = [];
      document.querySelectorAll('video,source').forEach(function(v){
        if (v.src) out.push(v.src);
        if (v.currentSrc) out.push(v.currentSrc);
      });
      var v = document.querySelector('video');
      if (v) { v.muted = true; try { v.play && v.play(); } catch(e) {} }
      if (out.length && window.CatClawSniffer) window.CatClawSniffer.onUrls(JSON.stringify(out));
    } catch(e) {}
  }, 500);
})();
"""

    private const val POLL_JS = """
(function(){
  try {
    var out = [];
    document.querySelectorAll('video,source').forEach(function(v){
      if (v.src) out.push(v.src);
      if (v.currentSrc) out.push(v.currentSrc);
    });
    var v = document.querySelector('video');
    if (v) { v.muted = true; try { v.play && v.play(); } catch(e) {} }
    return JSON.stringify(out);
  } catch(e) { return '[]'; }
})();
"""
}
