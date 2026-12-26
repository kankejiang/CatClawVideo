package com.catclaw.video

import com.catclaw.video.ui.AboutMeta
import com.catclaw.video.ui.ThirdPartyNotices
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** 猫爪音乐同款关于页的静态内容边界：链接/版权/许可清单不能残留音乐项目信息。 */
class AboutContentTest {
    @Test
    fun `about links target video repository and reuse community group`() {
        assertEquals("https://github.com/kankejiang/CatClawVideo", AboutMeta.REPO_URL)
        assertEquals(
            "https://github.com/kankejiang/CatClawVideo/blob/master/LICENSE",
            AboutMeta.LICENSE_URL,
        )
        assertEquals("https://qm.qq.com/q/Fhu3IEzqa4", AboutMeta.GROUP_URL)
        assertEquals("https://pd.qq.com/s/5jcvxut102?b=5", AboutMeta.QQ_CHANNEL_URL)
        assertFalse(AboutMeta.LICENSE_URL.contains("CatClawMusic"))
    }

    @Test
    fun `version is prefixed and copyright year follows current year`() {
        assertTrue(AboutMeta.versionName().startsWith("v"))
        assertEquals(AboutMeta.versionName(), "v${BuildConfig.VERSION_NAME}")
        assertEquals("© 2024-2026 CatClawVideo. All rights reserved.", AboutMeta.copyright(2026))
    }

    @Test
    fun `license notices are video components with valid upstream links`() {
        assertTrue(ThirdPartyNotices.components.size >= 6)
        assertTrue(ThirdPartyNotices.components.all { it.url.startsWith("https://") })
        assertTrue(ThirdPartyNotices.components.any { it.name.contains("Media3") })
        assertTrue(ThirdPartyNotices.MODIFICATION_NOTE.contains("影视"))
        assertTrue(ThirdPartyNotices.NOTICE_LOCATION.contains("THIRD-PARTY-NOTICES.md"))
    }
}
