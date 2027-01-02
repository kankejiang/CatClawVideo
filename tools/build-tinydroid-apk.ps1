# Build the Tinydroid bridge APK (JavaBridge/tinydroid/catclaw-bridge.apk).
# Usage: powershell -ExecutionPolicy Bypass -File tools\build-tinydroid-apk.ps1
# Keep this file ASCII-only: Windows PowerShell 5 reads it as ANSI.
$ErrorActionPreference = 'Continue'
$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path $repo 'JavaBridge\tinydroid'
$bridgeJar = Join-Path $repo 'JavaBridge\bridge.jar'
$out = Join-Path $repo '.zwork\tinydroid-apk'
$finalApk = Join-Path $root 'catclaw-bridge.apk'

# Locate JDK (javac + keytool)
$javaHome = $env:JAVA_HOME
if (-not $javaHome -or -not (Test-Path (Join-Path $javaHome 'bin\javac.exe'))) {
    $cands = @()
    if (Test-Path 'C:\Program Files\Android\openjdk') {
        $cands += Get-ChildItem 'C:\Program Files\Android\openjdk' -Directory | ForEach-Object { $_.FullName }
    }
    if (Test-Path 'C:\Program Files\Java') {
        $cands += Get-ChildItem 'C:\Program Files\Java' -Directory | ForEach-Object { $_.FullName }
    }
    $javaHome = $cands | Where-Object { Test-Path (Join-Path $_ 'bin\javac.exe') } | Select-Object -First 1
}
if (-not $javaHome) { throw 'JDK not found (set JAVA_HOME)' }
$env:JAVA_HOME = $javaHome
$env:PATH = "$javaHome\bin;$env:PATH"

# Locate Android SDK build-tools + android.jar
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$btRoot = Join-Path $sdk 'build-tools'
if (-not (Test-Path $btRoot)) { throw "Android SDK build-tools not found: $btRoot" }
$bt = Get-ChildItem $btRoot -Directory | Sort-Object Name -Descending | Where-Object { Test-Path (Join-Path $_.FullName 'd8.bat') } | Select-Object -First 1
if (-not $bt) { throw 'd8.bat not found in build-tools' }
$bt = $bt.FullName
$androidJar = Join-Path $sdk 'platforms\android-33\android.jar'
if (-not (Test-Path $androidJar)) {
    $p = Get-ChildItem (Join-Path $sdk 'platforms') -Directory | Sort-Object Name -Descending | Where-Object { Test-Path (Join-Path $_.FullName 'android.jar') } | Select-Object -First 1
    if (-not $p) { throw 'android.jar not found' }
    $androidJar = Join-Path $p.FullName 'android.jar'
}

# 0) rebuild bridge.jar (if build.cmd exists; otherwise bridge.jar must be prebuilt)
New-Item -ItemType Directory -Path $out -Force | Out-Null
if (Test-Path (Join-Path $repo 'JavaBridge\build.cmd')) {
    Push-Location (Join-Path $repo 'JavaBridge')
    & .\build.cmd *> (Join-Path $out 'bridge_build.log')
    $rc = $LASTEXITCODE
    Pop-Location
    if ($rc -ne 0) { throw 'bridge build failed (see .zwork\tinydroid-apk\bridge_build.log)' }
} else {
    "build.cmd not found; using prebuilt bridge.jar"
    'prebuilt bridge.jar' | Set-Content -Path (Join-Path $out 'bridge_build.log')
}

$stale = @(Get-ChildItem $out -Force | Where-Object { $_.Name -ne 'bridge_build.log' })
if ($stale.Count -gt 0) { $stale | Remove-Item -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $out 'classes') | Out-Null
New-Item -ItemType Directory -Path (Join-Path $out 'dex') | Out-Null

# 1) bridge-core.jar = bridge.jar without android/** and JAR_OWNED stubs
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$jarOwned = @(
    'com/github/catvod/spider/DexNative',
    'com/github/catvod/spider/Init',
    'com/github/catvod/spider/Proxy',
    'com/github/catvod/spider/BaseSpiderGuard'
)
$src = [System.IO.Compression.ZipFile]::OpenRead($bridgeJar)
$dst = [System.IO.Compression.ZipFile]::Open((Join-Path $out 'bridge-core.jar'), 'Create')
$n = 0
try {
    foreach ($e in $src.Entries) {
        if ($e.FullName -like 'android/*') { continue }
        if ($e.FullName.EndsWith('/')) { continue }
        $base = $e.FullName -replace '\.class$', ''
        $outer = ($base -split '\$')[0]
        if ($jarOwned -contains $outer) { continue }
        $ne = $dst.CreateEntry($e.FullName)
        $ins = $e.Open(); $outs = $ne.Open()
        $ins.CopyTo($outs); $outs.Dispose(); $ins.Dispose()
        $n++
    }
} finally { $dst.Dispose(); $src.Dispose() }
"bridge-core entries=$n"

# 2) javac entry classes (bridge entry + TVBox ThunderBridge from Android app)
$coreJar = Join-Path $out 'bridge-core.jar'
$classesDir = Join-Path $out 'classes'
$thunderJar = Join-Path $repo 'CatClawVideo.Android\app\libs\thunder.jar'
$thunderJava = Join-Path $repo 'CatClawVideo.Android\app\src\main\java\com\catclaw\video\ThunderBridge.java'
if (-not (Test-Path $thunderJar)) { throw "thunder.jar not found: $thunderJar" }
if (-not (Test-Path $thunderJava)) { throw "ThunderBridge.java not found: $thunderJava" }
& (Join-Path $javaHome 'bin\javac.exe') --release 11 -encoding UTF-8 -Xlint:-options -cp "$androidJar;$coreJar;$thunderJar" -d $classesDir (Join-Path $root 'src\bridge\AndroidMain.java') (Join-Path $root 'src\bridge\MainActivity.java') $thunderJava
if ($LASTEXITCODE -ne 0) { throw 'javac failed' }
"javac ok"

# 3) d8 (bundle gson/okhttp/okio/kotlin that spider jars link against + thunder)
$classes = @(Get-ChildItem $classesDir -Recurse -Filter *.class | ForEach-Object { $_.FullName })
$depsDir = Join-Path $repo 'JavaBridge\vendor\deps'
$deps = @('gson.jar','okhttp3.jar','okio.jar','kotlin-stdlib.jar') | ForEach-Object { Join-Path $depsDir $_ }
$d8 = Join-Path $bt 'd8.bat'
$d8Args = @('--min-api','30','--lib',$androidJar,'--output',(Join-Path $out 'dex'),$coreJar) + $deps + @($thunderJar) + $classes
& $d8 $d8Args
if ($LASTEXITCODE -ne 0) { throw 'd8 failed' }
"d8 ok"

# 4) package
& (Join-Path $bt 'aapt.exe') package -f -M (Join-Path $root 'AndroidManifest.xml') -I $androidJar -F (Join-Path $out 'base.apk')
if ($LASTEXITCODE -ne 0) { throw 'aapt failed' }
$zip = [System.IO.Compression.ZipFile]::Open((Join-Path $out 'base.apk'), 'Update')
try {
    $entry = $zip.CreateEntry('classes.dex', [System.IO.Compression.CompressionLevel]::Optimal)
    $s = $entry.Open()
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $out 'dex\classes.dex'))
    $s.Write($bytes, 0, $bytes.Length)
    $s.Dispose()
    # TVBox Thunder SDK arm64 native libs (same binaries Android app packages)
    $jniDir = Join-Path $repo 'CatClawVideo.Android\app\src\main\jniLibs\arm64-v8a'
    foreach ($libName in @('libxl_thunder_sdk.so','libxl_stat.so')) {
        $libPath = Join-Path $jniDir $libName
        if (-not (Test-Path $libPath)) { throw "native lib not found: $libPath" }
        $le = $zip.CreateEntry("lib/arm64-v8a/$libName", [System.IO.Compression.CompressionLevel]::NoCompression)
        $ls = $le.Open()
        $lb = [System.IO.File]::ReadAllBytes($libPath)
        $ls.Write($lb, 0, $lb.Length)
        $ls.Dispose()
    }
} finally { $zip.Dispose() }

# 5) align + sign
& (Join-Path $bt 'zipalign.exe') -f 4 (Join-Path $out 'base.apk') (Join-Path $out 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'zipalign failed' }
$ks = Join-Path $root 'debug.keystore'
if (-not (Test-Path $ks)) {
    & (Join-Path $javaHome 'bin\keytool.exe') -genkeypair -v -keystore $ks -storepass android -keypass android -alias catclaw -keyalg RSA -keysize 2048 -validity 3650 -dname "CN=CatClaw Test, OU=Dev, O=CatClaw, L=CN, S=CN, C=CN" | Out-Null
}
& (Join-Path $bt 'apksigner.bat') sign --ks $ks --ks-pass pass:android --key-pass pass:android --out $finalApk (Join-Path $out 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'apksigner failed' }
"done: $finalApk $((Get-Item $finalApk).Length)B"
