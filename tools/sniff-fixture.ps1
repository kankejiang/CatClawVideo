# Local H5 player-page fixture: simulates a "web page" playback route.
# It serves an HTML page whose JS fetches an m3u8 after ~1s, so WebView2 sniffing
# can be verified end to end.
#
# Usage: powershell -File tools\sniff-fixture.ps1 -Port 18090
#
# NOTE: the media URL inside the JS MUST be reachable from this machine. If it
# points at an unresolvable domain, WebView2 may fail before the network stack
# level that WebResourceRequested observes, and nothing gets sniffed (measured).
# So the page requests /media/index.m3u8 which this same listener answers.
#
# NOTE: keep this file ASCII-only. Windows PowerShell 5.1 reads .ps1 as the OEM
# codepage when there is no BOM; GBK trail bytes can swallow newlines and merge
# the `param` block into a comment line.
param([int]$Port = 18090)

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
Write-Host "[sniff-fixture] listening on http://127.0.0.1:$Port/"

$mediaUrl = "http://127.0.0.1:$Port/media/index.m3u8?token=fixture"

$page = @"
<!doctype html>
<html><head><meta charset="utf-8"><title>fixture player</title></head>
<body>
<div id="box">loading...</div>
<script>
  // Simulate an H5 player page: after a short delay it pulls the stream itself.
  setTimeout(function () {
    document.getElementById('box').textContent = 'fetching stream';
    fetch('$mediaUrl').catch(function () {});
  }, 900);
</script>
</body></html>
"@

$playlist = @"
#EXTM3U
#EXT-X-VERSION:3
#EXT-X-TARGETDURATION:4
#EXTINF:4.0,
segment1.ts
#EXT-X-ENDLIST
"@

while ($listener.IsListening) {
    try {
        $ctx = $listener.GetContext()
        $url = $ctx.Request.RawUrl
        $body = $page
        $ct = "text/html; charset=utf-8"
        if ($url -like "/media/*") {
            $body = $playlist
            $ct = "application/vnd.apple.mpegurl"
        }
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
        $ctx.Response.StatusCode = 200
        $ctx.Response.ContentType = $ct
        $ctx.Response.ContentLength64 = $bytes.Length
        $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        $ctx.Response.Close()
        Write-Host ("[sniff-fixture] " + $url)
    } catch {
        Write-Host "[sniff-fixture] stopped: $($_.Exception.Message)"
        break
    }
}
