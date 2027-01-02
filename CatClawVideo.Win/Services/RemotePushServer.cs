using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>网页推送订阅的结果（加载完成或失败）。</summary>
public sealed record RemoteSubscriptionResult(
    bool Ok, string Code, string Message, int Total = 0, int Playable = 0, string ActiveSite = "");

/// <summary>局域网遥控 / 推送需要宿主提供的回调。</summary>
public interface IRemotePushEvents
{
    string DeviceName { get; }
    string StatusJson();
    string MediaJson();
    void PushUrl(string url, string title);
    void Search(string keyword);
    Task<RemoteSubscriptionResult> PushSubscriptionAsync(string url, string name);
}

/// <summary>
/// 局域网站点推送 + 手机遥控 HTTP 服务（对位 Android PushServer / TVBox RemoteServer）。
/// 用原始 TcpListener 实现 HTTP/1.1，避免 HttpListener 的 URL ACL 需要管理员权限。
/// 端口固定从 19978 起，避开本地代理 9978..9999。
/// </summary>
public static class RemotePushServer
{
    private const int BasePort = 19978;
    private const int MaxPort = 19999;
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly object Gate = new();
    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static IRemotePushEvents? _events;
    private static int _port;

    public static bool IsRunning => _listener is not null;
    public static string Address => IsRunning ? $"http://{LocalIpv4() ?? "127.0.0.1"}:{_port}/" : "";

    public static string Start(IRemotePushEvents events)
    {
        lock (Gate)
        {
            _events = events;
            if (_listener is not null)
            {
                return Address;
            }
            for (var port = BasePort; port <= MaxPort; port++)
            {
                TcpListener? candidate = null;
                try
                {
                    candidate = new TcpListener(IPAddress.Any, port);
                    candidate.Start();
                    _listener = candidate;
                    _port = port;
                    _cts = new CancellationTokenSource();
                    _ = Task.Run(() => AcceptLoopAsync(candidate, _cts.Token));
                    return Address;
                }
                catch
                {
                    try { candidate?.Stop(); } catch { }
                }
            }
            return "";
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts = null;
            _port = 0;
        }
    }

    private static async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private static async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var stream = client.GetStream();
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));

                var buffer = new byte[16384];
                var headerBytes = new MemoryStream();
                var headerEnd = -1;
                while (headerEnd < 0 && headerBytes.Length < 65536)
                {
                    var read = await stream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        return;
                    }
                    headerBytes.Write(buffer, 0, read);
                    headerEnd = FindHeaderEnd(headerBytes.GetBuffer(), (int)headerBytes.Length);
                }
                if (headerEnd < 0)
                {
                    await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "Bad Request", ct)
                        .ConfigureAwait(false);
                    return;
                }
                var headerText = Encoding.ASCII.GetString(headerBytes.GetBuffer(), 0, headerEnd);
                var lines = headerText.Split("\r\n");
                if (lines.Length == 0)
                {
                    return;
                }
                var parts = lines[0].Split(' ');
                if (parts.Length < 2)
                {
                    await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "Bad Request", ct)
                        .ConfigureAwait(false);
                    return;
                }
                var method = parts[0].ToUpperInvariant();
                var target = parts[1];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1))
                {
                    var idx = line.IndexOf(':');
                    if (idx > 0)
                    {
                        headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
                    }
                }
                var contentLength = 0;
                if (headers.TryGetValue("Content-Length", out var cl))
                {
                    int.TryParse(cl, out contentLength);
                }
                contentLength = Math.Clamp(contentLength, 0, 65536);
                var body = "";
                if (contentLength > 0)
                {
                    var already = (int)headerBytes.Length - (headerEnd + 4);
                    var bodyBytes = new byte[contentLength];
                    var copied = Math.Min(already, contentLength);
                    if (copied > 0)
                    {
                        Buffer.BlockCopy(headerBytes.GetBuffer(), headerEnd + 4, bodyBytes, 0, copied);
                    }
                    while (copied < contentLength)
                    {
                        var read = await stream.ReadAsync(bodyBytes.AsMemory(copied, contentLength - copied), readCts.Token)
                            .ConfigureAwait(false);
                        if (read <= 0)
                        {
                            break;
                        }
                        copied += read;
                    }
                    body = Encoding.UTF8.GetString(bodyBytes, 0, copied);
                }

                var qIndex = target.IndexOf('?');
                var rawPath = qIndex >= 0 ? target[..qIndex] : target;
                var query = qIndex >= 0 ? ParseQuery(target[(qIndex + 1)..]) : new Dictionary<string, string>();
                if (method == "POST" && body.Length > 0)
                {
                    foreach (var pair in ParseQuery(body))
                    {
                        query[pair.Key] = pair.Value;
                    }
                }
                await RouteAsync(stream, method, rawPath, query, ct).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    if (client.Connected)
                    {
                        await WriteResponseAsync(client.GetStream(), 500, "text/plain; charset=utf-8",
                            "服务内部错误", ct).ConfigureAwait(false);
                    }
                }
                catch
                {
                }
            }
        }
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
            {
                return i;
            }
        }
        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var val = eq >= 0 ? pair[(eq + 1)..] : "";
            try
            {
                key = Uri.UnescapeDataString(key.Replace("+", " "));
                val = Uri.UnescapeDataString(val.Replace("+", " "));
            }
            catch
            {
            }
            map[key] = val;
        }
        return map;
    }

    private static async Task RouteAsync(NetworkStream stream, string method, string rawPath,
        Dictionary<string, string> query, CancellationToken ct)
    {
        var events = _events;
        if (events is null)
        {
            await WriteResponseAsync(stream, 503, "text/plain; charset=utf-8", "服务未启动", ct).ConfigureAwait(false);
            return;
        }
        var path = rawPath.TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        // TVBox 兼容：/push/<url 编码或 b64:>
        if (path.StartsWith("/push/", StringComparison.Ordinal))
        {
            var raw = path[6..];
            var url = raw.StartsWith("b64:", StringComparison.Ordinal)
                ? DecodeBase64Url(raw[4..])
                : UnescapePath(raw);
            if (url.Length == 0)
            {
                await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "缺少 url 参数", ct).ConfigureAwait(false);
                return;
            }
            events.PushUrl(url, query.GetValueOrDefault("title", "").Trim());
            await WriteResponseAsync(stream, 200, "text/plain; charset=utf-8", "ok", ct).ConfigureAwait(false);
            return;
        }

        switch (path)
        {
            case "/":
            case "/index.html":
            case "/push":
            case "/push.html":
            case "/source":
            case "/subscription":
                await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", BuildPage(events.DeviceName), ct)
                    .ConfigureAwait(false);
                return;
            case "/favicon.ico":
            case "/favicon.svg":
                await WriteResponseAsync(stream, 204, "image/x-icon", "", ct).ConfigureAwait(false);
                return;
            case "/api/status":
            case "/status":
            {
                JsonObject obj;
                try
                {
                    obj = JsonNode.Parse(events.StatusJson()) as JsonObject ?? new JsonObject();
                }
                catch
                {
                    obj = new JsonObject();
                }
                obj["app"] = "CatClawVideo";
                obj["running"] = true;
                obj["push"] = true;
                obj["search"] = true;
                obj["action"] = true;
                obj["media"] = true;
                obj["subscriptionPush"] = true;
                obj["name"] = events.DeviceName;
                obj["address"] = Address;
                try
                {
                    obj["media"] = JsonNode.Parse(events.MediaJson() ?? "null");
                }
                catch
                {
                    obj["media"] = null;
                }
                await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", obj.ToJsonString(Json), ct)
                    .ConfigureAwait(false);
                return;
            }
            case "/media":
                await WriteResponseAsync(stream, 200, "application/json; charset=utf-8",
                    string.IsNullOrWhiteSpace(events.MediaJson()) ? "null" : events.MediaJson(), ct).ConfigureAwait(false);
                return;
            case "/api/push":
            case "/push/url":
            {
                var url = query.GetValueOrDefault("url", "").Trim();
                if (url.Length == 0)
                {
                    await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "缺少 url 参数", ct).ConfigureAwait(false);
                    return;
                }
                events.PushUrl(url, query.GetValueOrDefault("title", "").Trim());
                await WriteResponseAsync(stream, 200, "text/plain; charset=utf-8", "已推送到电脑", ct).ConfigureAwait(false);
                return;
            }
            case "/api/search":
            {
                var keyword = (query.GetValueOrDefault("keyword") ?? query.GetValueOrDefault("title") ?? "").Trim();
                if (keyword.Length == 0)
                {
                    await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "缺少 keyword 参数", ct).ConfigureAwait(false);
                    return;
                }
                events.Search(keyword);
                await WriteResponseAsync(stream, 200, "text/plain; charset=utf-8", $"已在电脑上搜索「{keyword}」", ct)
                    .ConfigureAwait(false);
                return;
            }
            case "/api/subscription":
            {
                var url = query.GetValueOrDefault("url", "").Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    var err = new JsonObject
                    {
                        ["ok"] = false,
                        ["code"] = "invalid_url",
                        ["message"] = "请输入有效的 http(s) 订阅地址",
                    };
                    await WriteResponseAsync(stream, 400, "application/json; charset=utf-8", err.ToJsonString(Json), ct)
                        .ConfigureAwait(false);
                    return;
                }
                var name = query.GetValueOrDefault("name", "").Trim();
                if (name.Length > 60)
                {
                    name = name[..60];
                }
                RemoteSubscriptionResult result;
                try
                {
                    result = await events.PushSubscriptionAsync(url, name).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = new RemoteSubscriptionResult(false, "load_failed", "订阅加载失败：" + ex.Message);
                }
                if (result.Ok)
                {
                    var ok = new JsonObject
                    {
                        ["ok"] = true,
                        ["code"] = "loaded",
                        ["message"] = result.Message,
                        ["subscription"] = new JsonObject { ["name"] = string.IsNullOrWhiteSpace(name) ? TvBoxConfigService.SuggestName(url) : name },
                        ["stats"] = new JsonObject { ["total"] = result.Total, ["playable"] = result.Playable },
                        ["activeSite"] = result.ActiveSite,
                    };
                    await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", ok.ToJsonString(Json), ct)
                        .ConfigureAwait(false);
                }
                else
                {
                    var err = new JsonObject
                    {
                        ["ok"] = false,
                        ["code"] = result.Code,
                        ["message"] = result.Message,
                    };
                    await WriteResponseAsync(stream, 400, "application/json; charset=utf-8", err.ToJsonString(Json), ct)
                        .ConfigureAwait(false);
                }
                return;
            }
            case "/action":
            {
                var act = query.GetValueOrDefault("do", "");
                switch (act)
                {
                    case "search":
                        events.Search((query.GetValueOrDefault("word") ?? query.GetValueOrDefault("title") ?? "").Trim());
                        break;
                    case "push":
                        var u = query.GetValueOrDefault("url", "").Trim();
                        if (u.Length > 0)
                        {
                            events.PushUrl(u, query.GetValueOrDefault("title", "").Trim());
                        }
                        break;
                }
                await WriteResponseAsync(stream, 200, "text/plain; charset=utf-8", "ok", ct).ConfigureAwait(false);
                return;
            }
            default:
                await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "Not Found", ct).ConfigureAwait(false);
                return;
        }
    }

    private static string UnescapePath(string raw)
    {
        try
        {
            return Uri.UnescapeDataString(raw);
        }
        catch
        {
            return raw;
        }
    }

    private static string DecodeBase64Url(string raw)
    {
        try
        {
            var normalized = raw.Replace('-', '+').Replace('_', '/');
            var pad = normalized.Length % 4;
            if (pad > 0)
            {
                normalized += new string('=', 4 - pad);
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch
        {
            return "";
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string contentType,
        string text, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(text ?? "");
        var reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            404 => "Not Found",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "OK",
        };
        var header = $"HTTP/1.1 {status} {reason}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\n" +
                     "Cache-Control: no-store\r\n" +
                     "X-Content-Type-Options: nosniff\r\n" +
                     "Connection: close\r\n\r\n";
        var headBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        }
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static string LocalIpv4()
    {
        try
        {
            var candidates = new List<(int score, string ip)>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }
                var name = nic.Name.ToLowerInvariant();
                var nicScore = name.Contains("wi") || name.Contains("wlan") || name.Contains("wireless") ? 0
                    : name.Contains("eth") || name.Contains("以太") ? 1 : 2;
                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(addr.Address))
                    {
                        continue;
                    }
                    var ip = addr.Address.ToString();
                    if (ip.StartsWith("169.254."))
                    {
                        continue;
                    }
                    candidates.Add((nicScore, ip));
                }
            }
            return candidates.OrderBy(c => c.score).Select(c => c.ip).FirstOrDefault() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    private static string BuildPage(string deviceName)
    {
        var safeName = WebUtility.HtmlEncode(deviceName);
        return $$"""
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{safeName}} · 手机遥控</title>
<style>
:root{color-scheme:dark}
*{box-sizing:border-box}
body{margin:0;background:#0d0b09;color:#efe6d6;font:15px/1.6 system-ui,-apple-system,"Segoe UI",sans-serif}
.wrap{max-width:560px;margin:0 auto;padding:20px 16px 40px}
h1{font-size:20px;margin:8px 0 4px;font-weight:650}
.sub{color:#9b9182;font-size:12px;margin-bottom:18px}
.card{background:#181411;border:1px solid #33291f;border-radius:16px;padding:16px;margin-bottom:14px}
.card h2{font-size:12px;letter-spacing:.12em;color:#c99a55;margin:0 0 10px;font-weight:600}
.media-title{font-size:17px;font-weight:600;word-break:break-word}
.media-meta{font-size:12.5px;color:#9b9182;margin-top:4px;word-break:break-all}
.pill{display:inline-block;font-size:11px;padding:2px 8px;border-radius:99px;background:#2b2118;color:#d8b177;margin-right:6px}
.row{display:flex;gap:8px;margin-top:10px}
input{flex:1;min-width:0;background:#100d0a;color:#efe6d6;border:1px solid #3a2e22;border-radius:10px;padding:11px 12px;font-size:14px;outline:none}
input:focus{border-color:#c99a55}
button{background:#c99a55;color:#1c1309;border:0;border-radius:10px;padding:11px 15px;font-weight:650;font-size:14px;white-space:nowrap;cursor:pointer}
button:active{opacity:.8}
button.ghost{background:#2b2118;color:#efe6d6}
#msg{min-height:22px;color:#d8b177;font-size:13px;margin-top:10px;word-break:break-word}
.hint{font-size:11.5px;color:#7d7365;margin-top:8px}
</style>
</head>
<body>
<div class="wrap">
  <h1>猫爪影视 · 手机遥控</h1>
  <div class="sub" id="addr">正在连接电脑…</div>

  <div class="card">
    <h2>正在播放</h2>
    <div class="media-title" id="mediaTitle">暂无播放</div>
    <div class="media-meta" id="mediaMeta"></div>
  </div>

  <div class="card">
    <h2>在电脑上搜索</h2>
    <div class="row">
      <input id="kw" placeholder="输入片名 / 关键词" autocomplete="off">
      <button onclick="doSearch()">搜索</button>
    </div>
  </div>

  <div class="card">
    <h2>推送播放地址</h2>
    <div class="row">
      <input id="url" placeholder="粘贴 m3u8 / mp4 直链" autocomplete="off">
      <button onclick="pushUrl()">推送播放</button>
    </div>
    <div class="hint">电脑端会立即用播放器打开这条地址。</div>
  </div>

  <div class="card">
    <h2>推送订阅源 / 片源</h2>
    <div class="row">
      <input id="subName" placeholder="名称（可选）" autocomplete="off">
    </div>
    <div class="row">
      <input id="subUrl" placeholder="粘贴 http(s) 订阅地址" autocomplete="off">
      <button onclick="pushSub()">推送订阅</button>
    </div>
    <div class="hint">加载成功后电脑端会切换到这份订阅并刷新首页。</div>
  </div>

  <div id="msg"></div>
</div>
<script>
const $=s=>document.getElementById(s);
function say(t){$('msg').textContent=t||''}
function esc(s){return String(s==null?'':s).replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]))}
function fmt(sec){if(!isFinite(sec)||sec<0)return '00:00';sec=Math.floor(sec);const h=Math.floor(sec/3600),m=Math.floor(sec%3600/60),s=sec%60;return (h>0?String(h).padStart(2,'0')+':':'')+String(m).padStart(2,'0')+':'+String(s).padStart(2,'0')}
async function refresh(){
  try{
    const r=await fetch('/api/status',{cache:'no-store'});const j=await r.json();
    $('addr').textContent='已连接 · '+(j.name||'电脑');
    const m=j.media;
    if(m&&typeof m==='object'&&(m.title||m.url)){
      $('mediaTitle').textContent=m.title||'正在播放';
      const parts=[];
      if(m.playing===false)parts.push('已暂停');else if(m.playing===true)parts.push('播放中');
      if(m.episodeName)parts.push(m.episodeName);
      if(m.duration>0)parts.push(fmt(m.position)+' / '+fmt(m.duration));
      $('mediaMeta').innerHTML=parts.map(p=>'<span class="pill">'+esc(p)+'</span>').join(' ');
    }else{
      $('mediaTitle').textContent='暂无播放';
      $('mediaMeta').textContent='电脑端开始播放后会显示在这里';
    }
  }catch(e){
    $('addr').textContent='连接中断，正在重试…';
  }
}
async function post(path){
  const r=await fetch(path,{cache:'no-store'});const t=await r.text();
  if(!r.ok)throw new Error(t||('HTTP '+r.status));
  return t;
}
async function doSearch(){
  const w=$('kw').value.trim();if(!w)return say('请输入关键词');
  say('发送中…');
  try{await post('/api/search?keyword='+encodeURIComponent(w));say('已在电脑上搜索：'+w)}catch(e){say('失败：'+e.message)}
}
async function pushUrl(){
  const u=$('url').value.trim();if(!u)return say('请粘贴播放地址');
  say('发送中…');
  try{await post('/api/push?url='+encodeURIComponent(u)+'&title='+encodeURIComponent('手机推送'));say('已推送到电脑，即将开始播放')}catch(e){say('失败：'+e.message)}
}
async function pushSub(){
  const u=$('subUrl').value.trim();if(!u)return say('请粘贴订阅地址');
  say('电脑端正在加载订阅，请稍候…');
  try{
    const r=await fetch('/api/subscription?url='+encodeURIComponent(u)+'&name='+encodeURIComponent($('subName').value.trim()),{cache:'no-store'});
    const j=await r.json();
    if(j.ok){
      say('订阅已加载：'+(j.subscription&&j.subscription.name||'')+(j.stats?(' · 站点 '+j.stats.total+' / 可用 '+j.stats.playable):''));
    }else{
      say('失败：'+(j.message||'订阅加载失败'));
    }
  }catch(e){say('失败：'+e.message)}
}
$('kw').addEventListener('keydown',e=>{if(e.key==='Enter')doSearch()});
$('url').addEventListener('keydown',e=>{if(e.key==='Enter')pushUrl()});
refresh();setInterval(refresh,3000);
</script>
</body>
</html>
""";
    }
}
