package com.catclaw.video.data.update

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** 检查更新的纯逻辑回归：版本比较、Release 解析、更新说明清理与多源下载地址。 */
class AppUpdaterTest {

    private val sha = "2CC022F14C7DDD026795A91834A6D1279B52C632797896B523B14E945DEDB291"

    private val releaseJson = """
        {
          "tag_name": "v0.4.6",
          "html_url": "https://github.com/kankejiang/CatClawVideo/releases/tag/v0.4.6",
          "body": "# 猫爪影视 0.4.6\n\n## 下载与安装\n\n| 平台 | 文件 | 大小 | SHA256 |\n| --- | --- | --- | --- |\n| Windows | catclaw.video-0.4.6-Setup.exe | 395.31 MB | `A67AAB52F5D64381F4146249302682014C696CE84C57A861504C1734657580CF` |\n| Android | `CatClawVideo-Android-v0.4.6-release.apk` | 50.22 MB | `$sha` |\n\n## Android 更新\n### 首页切换站点\n- 直接定位当前勾选项。\n### 扫码推送\n- 同一 Wi-Fi 下扫码推送订阅。\n\n## Windows 更新\n### 不应出现在安卓弹窗\n- 这是 Windows 改动。\n\n## 验证\n- 不应出现验证记录。\n",
          "assets": [
            {"name": "catclaw.video-0.4.6-Setup.exe", "size": 414507700, "browser_download_url": "https://github.com/kankejiang/CatClawVideo/releases/download/v0.4.6/catclaw.video-0.4.6-Setup.exe", "digest": "sha256:a67aab52f5d64381f4146249302682014c696ce84c57a861504c1734657580cf"},
            {"name": "CatClawVideo-Android-v0.4.6-release.apk", "size": 52656318, "browser_download_url": "https://github.com/kankejiang/CatClawVideo/releases/download/v0.4.6/CatClawVideo-Android-v0.4.6-release.apk", "digest": "sha256:2cc022f14c7ddd026795a91834a6d1279b52c632797896b523b14e945dedb291"}
          ]
        }
    """.trimIndent()

    private val sha32 = "a".repeat(64)

    private val splitReleaseJson = """
        {
          "tag_name": "v0.5.3",
          "html_url": "https://github.com/kankejiang/CatClawVideo/releases/tag/v0.5.3",
          "body": "## Android 更新\n- 按架构分开打包",
          "assets": [
            {"name": "CatClawVideo-Android-v0.5.3-armeabi-v7a-release.apk", "size": 41000000, "browser_download_url": "https://example.test/v0.5.3/CatClawVideo-Android-v0.5.3-armeabi-v7a-release.apk", "digest": "sha256:$sha32"},
            {"name": "catclaw.video-0.5.3-Setup.exe", "size": 400000000, "browser_download_url": "https://example.test/v0.5.3/catclaw.video-0.5.3-Setup.exe", "digest": "sha256:$sha"},
            {"name": "CatClawVideo-Android-v0.5.3-arm64-v8a-release.apk", "size": 52000000, "browser_download_url": "https://example.test/v0.5.3/CatClawVideo-Android-v0.5.3-arm64-v8a-release.apk", "digest": "sha256:${sha.lowercase()}"}
          ]
        }
    """.trimIndent()

    @Test
    fun versionComparisonHandlesTagsAndDebugSuffix() {
        assertTrue(AppUpdater.compareVersions("v0.4.7", "0.4.6") > 0)
        assertTrue(AppUpdater.compareVersions("0.4.10", "0.4.9") > 0)
        assertTrue(AppUpdater.compareVersions("0.5", "0.4.66") > 0)
        assertEquals(0, AppUpdater.compareVersions("v0.4.6", "0.4.6-debug"))
        assertTrue(AppUpdater.compareVersions("0.4.5", "0.4.6") < 0)
        assertTrue(AppUpdateInfo("v0.4.6", "0.4.6", "", "", null, null, null, null)
            .isNewerThan("0.4.5"))
        assertFalse(AppUpdateInfo("v0.4.6", "0.4.6", "", "", null, null, null, null)
            .isNewerThan("0.4.6-debug"))
    }

    @Test
    fun parseReleaseSelectsApkAndDigest() {
        val info = AppUpdater.parseLatestRelease(releaseJson)
        assertEquals("v0.4.6", info.tag)
        assertEquals("0.4.6", info.latestVersion)
        assertEquals("CatClawVideo-Android-v0.4.6-release.apk", info.apkName)
        assertEquals(52656318L, info.apkSize)
        assertEquals(sha.lowercase(), info.sha256)
        assertTrue(info.apkUrl!!.endsWith("v0.4.6/CatClawVideo-Android-v0.4.6-release.apk"))
        assertEquals("https://github.com/kankejiang/CatClawVideo/releases/tag/v0.4.6", info.releasePageUrl)
        assertTrue(info.hasApk)
        assertEquals("50.2 MB", info.displaySize)
    }

    @Test
    fun parseReleaseFallsBackToBodyShaAndKeepsNoApkCase() {
        val withoutDigest = releaseJson.replace(
            "\"digest\": \"sha256:2cc022f14c7ddd026795a91834a6d1279b52c632797896b523b14e945dedb291\"",
            "\"digest\": null",
        )
        val info = AppUpdater.parseLatestRelease(withoutDigest)
        assertEquals(sha.lowercase(), info.sha256)

        val noApk = """{"tag_name":"v0.5.0","html_url":"https://example.test/r","body":"## 更新\n- 修复问题","assets":[]}"""
        val info2 = AppUpdater.parseLatestRelease(noApk)
        assertFalse(info2.hasApk)
        assertNull(info2.apkUrl)
        assertNull(info2.sha256)
    }

    @Test
    fun parseSplitReleasePicksArtifactForDeviceAbi() {
        // 两个分架构 APK 同时挂在 Release 上（且 32 位排在前面）：arm64 设备必须拿到 64 位包。
        val arm64 = AppUpdater.parseLatestRelease(splitReleaseJson, listOf("arm64-v8a", "armeabi-v7a"))
        assertEquals("CatClawVideo-Android-v0.5.3-arm64-v8a-release.apk", arm64.apkName)
        assertEquals(52000000L, arm64.apkSize)
        assertTrue(arm64.apkUrl!!.endsWith("/CatClawVideo-Android-v0.5.3-arm64-v8a-release.apk"))
        assertEquals(sha.lowercase(), arm64.sha256)

        val arm32 = AppUpdater.parseLatestRelease(splitReleaseJson, listOf("armeabi-v7a", "armeabi"))
        assertEquals("CatClawVideo-Android-v0.5.3-armeabi-v7a-release.apk", arm32.apkName)
        assertEquals(41000000L, arm32.apkSize)
        assertTrue(arm32.apkUrl!!.endsWith("/CatClawVideo-Android-v0.5.3-armeabi-v7a-release.apk"))
        assertEquals(sha32, arm32.sha256)

        val oldAbiName = AppUpdater.parseLatestRelease(splitReleaseJson, listOf("armeabi"))
        assertEquals("CatClawVideo-Android-v0.5.3-armeabi-v7a-release.apk", oldAbiName.apkName)

        // 旧版没有 ABI 后缀的单个通用包仍兼容。
        val legacy = AppUpdater.parseLatestRelease(releaseJson, listOf("arm64-v8a"))
        assertEquals("CatClawVideo-Android-v0.4.6-release.apk", legacy.apkName)

        // Gradle 的 flavor 默认输出名没有 "Android" 字样，也必须能按 ABI 选中。
        val flavorNames = """{"tag_name":"v0.5.3","assets":[
            {"name":"app-arm64-release.apk","size":68464637,"browser_download_url":"https://example.test/app-arm64-release.apk"},
            {"name":"app-arm32-release.apk","size":39412790,"browser_download_url":"https://example.test/app-arm32-release.apk"}
        ]}"""
        assertEquals(
            "app-arm64-release.apk",
            AppUpdater.parseLatestRelease(flavorNames, listOf("arm64-v8a", "armeabi-v7a")).apkName,
        )
        assertEquals(
            "app-arm32-release.apk",
            AppUpdater.parseLatestRelease(flavorNames, listOf("armeabi-v7a")).apkName,
        )
    }

    @Test
    fun formatReleaseNotesKeepsOnlyAndroidChangelog() {
        val notes = AppUpdater.formatReleaseNotes(
            """
            # 猫爪影视 0.4.6

            ## 下载与安装
            | 平台 | 文件 |
            | --- | --- |
            | Android | apk |

            ## Android 更新
            ### 首页切换站点
            - 直接定位**当前勾选项**。
            ### 扫码推送
            - 同一 Wi-Fi 下扫码推送订阅。

            ## Windows 更新
            ### Windows Only
            - 不应出现。

            ## 验证
            - 不应出现验证记录。
            """.trimIndent(),
        )
        assertTrue(notes.contains("▸ 首页切换站点"))
        assertTrue(notes.contains("• 直接定位当前勾选项。"))
        assertTrue(notes.contains("▸ 扫码推送"))
        assertTrue(notes.contains("• 同一 Wi-Fi 下扫码推送订阅。"))
        assertFalse(notes.contains("Windows Only"))
        assertFalse(notes.contains("不应出现验证记录"))
        assertFalse(notes.contains("| 平台"))
        assertFalse(notes.contains("**"))
    }

    @Test
    fun formatReleaseNotesFallsBackWhenNoNamedSections() {
        val notes = AppUpdater.formatReleaseNotes("# 0.5.0\n\n- 修复 A\n- 优化 B\n\n## 下载\n- 忽略下载说明")
        assertTrue(notes.contains("• 修复 A"))
        assertTrue(notes.contains("• 优化 B"))
        assertFalse(notes.contains("忽略下载说明"))
        assertEquals("该版本没有提供更新说明。", AppUpdater.formatReleaseNotes("   "))
    }

    @Test
    fun downloadMirrorsOnlyApplyToGithubUrls() {
        val direct = "https://github.com/kankejiang/CatClawVideo/releases/download/v0.4.6/app.apk"
        val urls = AppUpdater.buildDownloadUrls(direct)
        assertEquals(direct, urls.first())
        assertTrue(urls.any { it.startsWith("https://gh-proxy.com/") && it.endsWith(direct) })
        assertTrue(urls.any { it.startsWith("https://ghfast.top/") })
        assertTrue(urls.any { it.startsWith("https://ghproxy.net/") })
        assertTrue(urls.size >= 4)

        val custom = "https://mirror.example.test/app.apk"
        assertEquals(listOf(custom), AppUpdater.buildDownloadUrls(custom))
        assertTrue(AppUpdater.buildDownloadUrls("  ").isEmpty())
    }

    @Test
    fun humanReadableSizesAndSpeeds() {
        assertEquals("0 B", AppUpdater.formatBytes(0))
        assertEquals("1023 B", AppUpdater.formatBytes(1023))
        assertEquals("1.0 KB", AppUpdater.formatBytes(1024))
        assertEquals("50.2 MB", AppUpdater.formatBytes(52656318))
        assertEquals("512 KB/s", AppUpdater.formatSpeed(512.0 * 1024.0))
        assertEquals("2.0 MB/s", AppUpdater.formatSpeed(2.0 * 1024.0 * 1024.0))
        assertEquals("", AppUpdater.formatSpeed(0.0))

        val progress = AppUpdateProgress(downloaded = 26_000_000, total = 52_000_000, bytesPerSecond = 1.0, source = "gh-proxy.com")
        assertNotNull(progress.fraction)
        assertEquals(50, progress.percent)
        assertNull(AppUpdateProgress(10, -1, 0.0, "x").fraction)
    }
}
