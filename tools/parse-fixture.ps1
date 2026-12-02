# Fixture for "web page route + JSON parse API" (TVBox parses type=1).
#
# Simulates the most common TVBox subscription shape:
#   /h5/player?vid=xxx   <- playerContent returns a web page URL (mpv cannot play it)
#   /jx/parse?url=...    <- JSON parse API from subscription parses, returns {"url": "<direct>"}
#   /media/index.m3u8    <- the resolved direct URL (a playable m3u8)
#
# Used to verify end to end: ParseResolver detects "this is a web page" -> calls the
# parse API -> gets back a direct URL that mpv can play.
#
# Usage: powershell -File tools\parse-fixture.ps1 -Port 18100
#
# Keep this file ASCII-only: Windows PowerShell 5.1 reads a BOM-less .ps1 as the OEM
# codepage, and GBK trail bytes can swallow newlines (the `param` line gets eaten and
# the port turns out empty).
param([int]$Port = 18100)

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
Write-Host "[parse-fixture] listening on http://127.0.0.1:$Port/"

$mediaUrl = "http://127.0.0.1:$Port/media/index.m3u8"

$page = @"
<!doctype html><html><head><meta charset="utf-8"><title>h5 player</title></head>
<body><div id="p">h5 player page (not a media url)</div></body></html>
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
        if ($url -like "/jx/parse*") {
            # Parse API: swap the web page URL for a direct URL.
            # Real APIs also sign requests; simplified here.
            $bodyText = '{"code":200,"msg":"ok","data":{"url":"' + $mediaUrl + '"}}'
            $ct = "application/json; charset=utf-8"
        } elseif ($url -like "/media/*") {
            $bodyText = $playlist
            $ct = "application/vnd.apple.mpegurl"
        } else {
            $bodyText = $page
            $ct = "text/html; charset=utf-8"
        }
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($bodyText)
        $ctx.Response.StatusCode = 200
        $ctx.Response.ContentType = $ct
        $ctx.Response.ContentLength64 = $bytes.Length
        $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        $ctx.Response.Close()
        Write-Host ("[parse-fixture] " + $url)
    } catch {
        Write-Host "[parse-fixture] stopped: $($_.Exception.Message)"
        break
    }
}
