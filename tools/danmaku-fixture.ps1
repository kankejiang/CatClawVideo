# 本地弹幕 fixture：模拟弹弹play 兼容接口，返回 comments[].p/m
# 用法：powershell -File tools\danmaku-fixture.ps1 -Port 18080
param([int]$Port = 18080)

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
Write-Host "[fixture] listening on http://127.0.0.1:$Port/"

$json = @'
{"count":6,"comments":[
{"cid":1,"p":"1.00,1,25,16777215,[2026-01-01]","m":"本地弹幕 fixture 1"},
{"cid":2,"p":"2.00,1,25,16711680,[2026-01-01]","m":"本地弹幕 fixture 2"},
{"cid":3,"p":"3.00,5,25,65280,[2026-01-01]","m":"顶部弹幕 fixture"},
{"cid":4,"p":"4.00,4,25,255,[2026-01-01]","m":"底部弹幕 fixture"},
{"cid":5,"p":"5.00,1,25,16777215,[2026-01-01]","m":"本地弹幕 fixture 5"},
{"cid":6,"p":"6.00,1,25,16777215,[2026-01-01]","m":"本地弹幕 fixture 6"}
]}
'@

while ($listener.IsListening) {
    try {
        $context = $listener.GetContext()
        $raw = $context.Response.OutputStream
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
        $context.Response.StatusCode = 200
        $context.Response.ContentType = "application/json; charset=utf-8"
        $context.Response.ContentLength64 = $bytes.Length
        $raw.Write($bytes, 0, $bytes.Length)
        $raw.Close()
        Write-Host ("[fixture] " + $context.Request.RawUrl)
    } catch {
        Write-Host "[fixture] stopped: $($_.Exception.Message)"
        break
    }
}
