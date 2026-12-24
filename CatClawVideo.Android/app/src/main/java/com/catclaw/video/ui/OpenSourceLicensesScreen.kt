package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.R
import com.catclaw.video.ui.theme.CatClaw

data class ThirdPartyComponent(
    val name: String,
    val version: String,
    val license: String,
    val url: String,
    val usage: String,
    val modified: Boolean = false,
)

/** 随影视 APK 分发的主要开源组件；完整第三方声明（含非开源原生库）见仓库 THIRD-PARTY-NOTICES.md。 */
object ThirdPartyNotices {
    val components: List<ThirdPartyComponent> = listOf(
        ThirdPartyComponent(
            name = "AndroidX / Jetpack Compose / Media3",
            version = "Compose BOM 2026.09.00 / Media3 1.10.1",
            license = "Apache-2.0",
            url = "https://github.com/androidx/androidx",
            usage = "界面、生命周期、导航与 ExoPlayer 播放",
        ),
        ThirdPartyComponent(
            name = "Kotlin / kotlinx.serialization",
            version = "2.4.20 / 1.11.0",
            license = "Apache-2.0",
            url = "https://github.com/JetBrains/kotlin",
            usage = "Kotlin 运行时与配置数据解析",
        ),
        ThirdPartyComponent(
            name = "OkHttp / Okio",
            version = "3.12.11 / 2.8.0",
            license = "Apache-2.0",
            url = "https://github.com/square/okhttp",
            usage = "订阅、更新与爬虫运行时网络请求",
        ),
        ThirdPartyComponent(
            name = "Gson",
            version = "2.11.0",
            license = "Apache-2.0",
            url = "https://github.com/google/gson",
            usage = "TVBox 配置与接口 JSON 解析",
        ),
        ThirdPartyComponent(
            name = "Coil",
            version = "2.7.0",
            license = "Apache-2.0",
            url = "https://github.com/coil-kt/coil",
            usage = "海报与封面异步加载",
        ),
        ThirdPartyComponent(
            name = "Jsoup",
            version = "1.18.3",
            license = "MIT",
            url = "https://github.com/jhy/jsoup",
            usage = "网页型源与播放地址解析",
        ),
        ThirdPartyComponent(
            name = "ZXing core",
            version = "3.5.3",
            license = "Apache-2.0",
            url = "https://github.com/zxing/zxing",
            usage = "壳源扫码登录二维码生成",
        ),
        ThirdPartyComponent(
            name = "NanoHTTPD",
            version = "2.3.1",
            license = "BSD-3-Clause",
            url = "https://github.com/NanoHttpd/nanohttpd",
            usage = "局域网手机推送与本地代理",
        ),
        ThirdPartyComponent(
            name = "QuickJS Android wrapper",
            version = "2.1.0",
            license = "Apache-2.0",
            url = "https://github.com/HarlonWang/quickjs-android",
            usage = "JavaScript 脚本源运行时",
        ),
        ThirdPartyComponent(
            name = "Node.js Mobile",
            version = "24.20.0",
            license = "MIT",
            url = "https://github.com/FongMi/nodejs-mobile",
            usage = "猫源 Node.js 爬虫运行时（arm64-v8a / armeabi-v7a）",
        ),
    )

    const val MODIFICATION_NOTE: String =
        "以上组件按各自许可证随应用分发；影视未修改其上游源码。" +
            "部分闭源或受限原生库（如 libp2p、迅雷 SDK）不属于开源组件，另见完整声明。"

    const val NOTICE_LOCATION: String =
        "完整第三方声明见仓库根目录 THIRD-PARTY-NOTICES.md。"
}

/** 开源许可声明页 —— 复用猫爪音乐 OpenSourceLicensesScreen 的卡片布局与配色语言。 */
@Composable
fun OpenSourceLicensesScreen(onBack: () -> Unit) {
    val colors = CatClaw.colors
    val ink = colors.textPrimary
    val dim = colors.textSecondary
    val accent = colors.brand

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(colors.background)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        Column(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .widthIn(max = 600.dp)
                .fillMaxWidth()
                .fillMaxHeight()
                .padding(horizontal = 16.dp, vertical = 12.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                AboutBackTile(onBack = onBack, description = stringResource(R.string.GoBack))
                Spacer(Modifier.width(12.dp))
                Text(
                    text = stringResource(R.string.licenses_title),
                    fontSize = 20.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
            }
            Spacer(Modifier.height(10.dp))

            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text(text = stringResource(R.string.licenses_intro), fontSize = 11.sp, color = dim)
                ThirdPartyNotices.components.forEach { component ->
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .aboutGlass(colors, corner = 14)
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(
                                text = component.name,
                                fontSize = 14.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = ink,
                                modifier = Modifier.weight(1f),
                            )
                            Text(text = component.license, fontSize = 11.sp, color = accent)
                        }
                        Text(
                            text = buildString {
                                val shown = component.version
                                append(if (shown.firstOrNull()?.isDigit() == true) "v$shown" else shown)
                                if (component.modified) {
                                    append("  ·  ")
                                    append(stringResource(R.string.licenses_modified))
                                }
                            },
                            fontSize = 10.sp,
                            color = dim,
                        )
                        Text(text = component.usage, fontSize = 11.sp, color = dim)
                        Text(
                            text = component.url,
                            fontSize = 10.sp,
                            color = accent,
                            maxLines = 1,
                        )
                    }
                }

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .aboutGlass(colors, corner = 14)
                        .padding(horizontal = 12.dp, vertical = 10.dp),
                ) {
                    Text(
                        text = stringResource(R.string.licenses_modifications),
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = ink,
                    )
                    Text(
                        text = ThirdPartyNotices.MODIFICATION_NOTE,
                        fontSize = 10.sp,
                        color = dim,
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = ThirdPartyNotices.NOTICE_LOCATION,
                        fontSize = 10.sp,
                        color = dim,
                    )
                }
                Spacer(Modifier.height(12.dp))
            }
        }
    }
}
