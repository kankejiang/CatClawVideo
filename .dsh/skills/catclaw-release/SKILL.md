---
name: catclaw-release
description: 猫爪影视（CatClawVideo）双端发版流程：汇总上个 tag 之后的提交、升版本号、构建 Windows 安装包与 Android arm32/arm64 APK、验签验版本、更新 CHANGELOG、提交推送 GitHub/Gitee、创建 GitHub Release 并核对资产摘要。用于「发布新版本 / 发版 / 出安装包 / 补更新日志」这类重复请求。
whenToUse: 用户要求发布猫爪影视新版本、生成 Setup/APK、写更新日志或创建 Release 时；也包括只交付 APK 但需要升版本号与验签的场景。
---

# 猫爪影视 双端发版

本仓库双端同版本线：Windows `CatClawVideo.Win.csproj` 的 `<Version>` 与 Android
`versionName` 保持一致，Android `versionCode` 每次发布 +1。
发版前不要发明新流程，按下面顺序做，每一步都有实际踩过的坑。

## 0. 摸清基线（必须先做）

```powershell
cd D:\Code\CatClawVideo
$env:GIT_TERMINAL_PROMPT='0'
git fetch --tags origin
git describe --tags --abbrev=0          # 上个发布 tag，例如 v0.6.1
git log --oneline (git describe --tags --abbrev=0)..HEAD   # 本次要写进日志的提交
git status --short                      # 未提交改动（自己的 + 别人的都要认领清楚）
gh release list --limit 3               # 远端真实发布，防止重复发同一版本
```

判断新版本号：远端最新 release 是 `vX.Y.Z` → 本次 `X.Y.(Z+1)`；只发 Android 也照样升 `versionCode`。

## 1. 升版本号

- Android：`CatClawVideo.Android/app/build.gradle.kts` → `versionCode` +1、`versionName`
- Windows：`CatClawVideo.Win/CatClawVideo.Win.csproj` → `<Version>`

## 2. 环境准备（四个坑，都在本机发生过）

```powershell
# 2.1 JAVA_HOME 默认指向不存在的 openjdk\jdk-21.0.8，gradlew / apksigner 都会挂
$env:JAVA_HOME='C:\Program Files\Android\Android Studio\jbr'

# 2.2 Chaquopy 硬编码要求 Python 3.11
& "$env:LOCALAPPDATA\Programs\Python\Python311\python.exe" --version
# 缺失：winget install --id Python.Python.3.11 --source winget --scope user --accept-package-agreements --accept-source-agreements

# 2.3 签名库已停止追踪，本地可能缺失
if (-not (Test-Path catclaw-kt.keystore)) {
  git checkout 8b08b1f^ -- catclaw-kt.keystore   # 二进制安全
  git reset -q HEAD -- catclaw-kt.keystore
}

# 2.4 Windows 打包需要 cargo（不在默认 PATH）与 Inno Setup 7
$env:PATH = "$env:USERPROFILE\.cargo\bin;$env:PATH"
# 缺 Inno：winget install --id JRSoftware.InnoSetup.7 --source winget --scope user --accept-package-agreements --accept-source-agreements
```

签名证书应为 `CN=CatClawVideo KT` / SHA-256 `f7d616a6…e634`；与上版不一致就停下来查，别发。

## 3. 构建

```powershell
# Android：按 ABI 出两个包
cd CatClawVideo.Android
.\gradlew.bat :app:assembleArm32Release :app:assembleArm64Release --console=plain
.\gradlew.bat :app:testArm64DebugUnitTest --console=plain
cd ..

# Windows：一条脚本（Rust → dotnet publish self-contained → Inno Setup）
.\build-win-release.ps1 -NoPause
```

- 单元测试任务名是 `:app:testArm64DebugUnitTest`；`testArm64ReleaseUnitTest` **不存在**。
- 结果数从 `app\build\test-results\testArm64DebugUnitTest\*.xml` 汇总 `<testsuite tests/failures>`。
- Windows 产物：`release\windows\catclaw.video-<ver>-Setup.exe`；
  Rust 的 `catclaw_core.dll` 若源码未变会被 cargo 判为 up-to-date，属正常。
- Chaquopy 阶段会临时编译 Python 依赖，构建耗时可达数分钟，别当卡死。

## 4. 验收（不通过不发）

```powershell
$bt='C:\Users\lvjin\AppData\Local\Android\Sdk\build-tools\36.0.0'
& "$bt\aapt2.exe" dump badging <apk> | Select-String '^package:|^native-code:'
& "$bt\apksigner.bat" verify --print-certs <apk>
(Get-Item 'CatClawVideo.Win\bin\win-release\publish\CatClawVideo.exe').VersionInfo.FileVersion
Get-FileHash <每个资产> -Algorithm SHA256
```

需要真机/模拟器时：`10.0.0.108` 上有 AVD `lx-verify`（x86_64 + arm64 翻译，可装 arm64 包）与
`catclaw-api28-x86` 等；`adb root` 后可直接读
`/data/data/com.catclaw.video.kt/files/diagnostic/boot.log` 验证启动轨迹。
32 位行为只能在 32 位设备上真验，别把 64 位模拟器结果说成已验证。

## 5. 写 CHANGELOG

`CHANGELOG.md` 顶部插入，风格照既有条目：

```markdown
## <ver> — <YYYY-MM-DD>

> 一句话总览（本次重点 + 用户能感知的现象）

### Windows
- **加粗小标题**：原因 → 做法 → 效果

### Android
- 同上

## 验证
- 实际跑过的命令与结果（构建、单测数、aapt2/apksigner、真机验证）
- 未验证的部分要写明「待复测」
```

规则：数字（单测数、体积、版本号）必须来自本次实际输出；没做的验证不许写。

## 6. 提交推送

```powershell
git add -A CatClawVideo.Android CatClawVideo.Win/CatClawVideo.Win.csproj CHANGELOG.md
git commit -F <临时说明文件>      # 仓库风格：chore(release): <ver> —— <一句话>
git push gitee master
git push origin master
```

GitHub 443 偶发被墙（`Failed to connect to github.com port 443`）时走 108 中转：

```powershell
$p = Start-Process ssh -ArgumentList '-N','-D','18091','-o','BatchMode=yes','root@10.0.0.108' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3
git -c http.proxy=socks5h://127.0.0.1:18091 push origin master
Stop-Process -Id $p.Id -Force
```

提交说明用 `[System.IO.File]::WriteAllText(path, text, UTF8Encoding($false))` 写临时文件，
不要用 `Out-File`（会带 BOM / 改编码）。

## 7. 发 Release（资产命名固定）

```
catclaw.video-<ver>-Setup.exe
CatClawVideo-Android-v<ver>-arm64-v8a-release.apk
CatClawVideo-Android-v<ver>-armeabi-v7a-release.apk
```

```powershell
gh release create v<ver> <三个资产绝对路径> `
  --title '猫爪影视 <ver>（Windows + Android）' `
  --notes-file <说明.md> --target master
gh release view v<ver> --json tagName,isDraft,isPrerelease,assets
gh api repos/kankejiang/CatClawVideo/git/ref/tags/v<ver> --jq '.object.sha'
git rev-parse HEAD            # 必须与上一行相同
```

Release 说明 = CHANGELOG 条目 + `## 下载` 表格（文件名 / 大小 / SHA256）+ 安装提示
（Android 按 ABI 选包、签名一致可覆盖安装、包名 `com.catclaw.video.kt` 与旧 MAUI 版可共存）。

## 8. 收尾回报

- `git status` 干净；tag == HEAD；release 非 draft / 非 prerelease；资产 digest 与本地 SHA256 一致
- 回报里给出：版本号、三个文件大小与 SHA256、Release 链接、**实际验证项**与**未验证项**

## 只交付 APK 不发版的变体

用户明确说「只交付 APK、不上传不发布」时：跳过第 6/7 步（不 commit、不 push、不发 Release），
但仍要升版本号、构建、`aapt2`/`apksigner` 核对，并把包复制到 `artifacts/` 后 `present`。

## 常见失败对照表

| 现象 | 原因 / 修法 |
|---|---|
| `JAVA_HOME is set to an invalid directory` | 用 Android Studio 的 jbr（2.1） |
| `is not a valid Python 3.11 command` | 装 Python 3.11（2.2） |
| `Keystore file ... not found for signing config` | 从 git 历史恢复（2.3） |
| `KeytoolException: Tag number over 30 is not supported` | keystore 被 `git show ... >` 文本重定向写坏了，重新用 `git checkout` 恢复 |
| `Cannot locate tasks that match ':app:testArm64ReleaseUnitTest'` | 用 `:app:testArm64DebugUnitTest` |
| Windows 脚本 `未找到 Inno Setup 的 ISCC.exe` | 装 Inno Setup 7（2.4） |
| `cargo: 无法将...识别为 cmdlet` | PATH 加 `%USERPROFILE%\.cargo\bin` |
| `git push origin` 卡 port 443 | SOCKS 中转（6） |
| Kotlin 报 `Unresolved reference 'getRuntime'` | 类里有同名 `Runtime` data class，写 `java.lang.Runtime.getRuntime()` |
