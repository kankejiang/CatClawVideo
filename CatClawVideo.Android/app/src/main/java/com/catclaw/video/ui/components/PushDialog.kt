package com.catclaw.video.ui.components

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.diagnostic.AppLog
import com.catclaw.video.data.push.PushWebRules
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import com.google.zxing.BarcodeFormat
import com.google.zxing.qrcode.QRCodeWriter
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 站点推送弹窗（对齐 TVBox `PushActivity` 的「电视出码、手机扫码」流程）。
 *
 * <p>电视端常驻一个局域网 HTTP 服务，这里把地址生成二维码给手机扫；
 * 手机打开后可以直接粘贴订阅源地址并推送到电视 —— 不用拿遥控器逐字输入。
 * 同一个页面还保留推片、搜索、直播源与弹幕接口等遥控功能。</p>
 */
@Composable
fun PushDialog(
    container: AppContainer,
    onDismiss: () -> Unit,
) {
    val address by container.pushAddress.collectAsStateWithLifecycle()
    val starting by container.pushStarting.collectAsStateWithLifecycle()
    var qr by remember { mutableStateOf<Bitmap?>(null) }
    var startError by remember { mutableStateOf<String?>(null) }
    val compact = LocalConfiguration.current.screenHeightDp < 600
    val qrSize = if (compact) 164.dp else 212.dp
    // 源配置页与设置页都扫这张码：直接落到网页的「站点推送」标签。
    val target = runCatching { PushWebRules.sourcePageUrl(address.orEmpty()) }
        .getOrElse {
            AppLog.w("PushDialog", "生成推送地址失败", it)
            ""
        }

    // 服务本应在 AppContainer 初始化时就起来了；这里兜底重试一次
    LaunchedEffect(Unit) {
        if (container.pushAddress.value == null) {
            runCatching { container.startPushServer() }
                .onFailure {
                    startError = "推送服务启动失败：${it.message ?: it.javaClass.simpleName}"
                    AppLog.e("PushDialog", "启动推送服务失败", it)
                }
        }
    }

    LaunchedEffect(target) {
        qr = target.takeIf { it.isNotBlank() }?.let {
            withContext(Dispatchers.Default) { generateQr(it) }
        }
    }

    val colors = CatClaw.colors
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = Space.lg, vertical = Space.md),
            contentAlignment = Alignment.Center,
        ) {
            Column(
                modifier = Modifier
                    .widthIn(max = 460.dp)
                    .clip(RoundedCornerShape(Radius.lg))
                    .background(colors.surface)
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = Space.xl, vertical = if (compact) Space.lg else Space.xl),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = "站点推送 · 手机扫码",
                    style = MaterialTheme.typography.titleMedium,
                    color = colors.textPrimary,
                )
                Spacer(Modifier.height(Space.xs))
                startError?.let {
                    Text(
                        text = it,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.danger,
                        textAlign = TextAlign.Center,
                    )
                    Spacer(Modifier.height(Space.xs))
                }
                Text(
                    text = "手机与电视连接同一个 Wi-Fi，用相机或浏览器扫码",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                    textAlign = TextAlign.Center,
                )

                Spacer(Modifier.height(if (compact) Space.sm else Space.lg))
                Box(
                    modifier = Modifier
                        .size(qrSize)
                        .clip(RoundedCornerShape(Radius.md))
                        .background(Color.White),
                    contentAlignment = Alignment.Center,
                ) {
                    val bmp = qr
                    when {
                        bmp != null -> Image(
                            bitmap = bmp.asImageBitmap(),
                            contentDescription = "站点推送地址二维码",
                            modifier = Modifier.fillMaxSize().padding(10.dp),
                        )
                        starting -> CircularProgressIndicator(
                            modifier = Modifier.size(28.dp),
                            color = colors.brand,
                            strokeWidth = 2.dp,
                        )
                        else -> Text(
                            text = "服务启动失败\n端口被占用",
                            style = MaterialTheme.typography.labelSmall,
                            color = Color(0xFF8A8A93),
                            textAlign = TextAlign.Center,
                        )
                    }
                }

                Spacer(Modifier.height(if (compact) Space.sm else Space.md))
                Text(
                    text = address ?: if (starting) "正在启动推送服务…" else "推送服务未启动",
                    style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                    color = colors.textSecondary,
                    textAlign = TextAlign.Center,
                )
                Spacer(Modifier.height(Space.xs))
                Text(
                    text = "扫码后在手机上粘贴订阅源地址，选择线路并推送到电视；也可以推片、搜索和切换接口",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                    textAlign = TextAlign.Center,
                )

                Spacer(Modifier.height(if (compact) Space.md else Space.lg))
                Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                    SecondaryButton(
                        text = "刷新地址",
                        onClick = {
                            startError = null
                            runCatching { container.startPushServer() }
                                .onFailure {
                                    startError = "推送服务启动失败：${it.message ?: it.javaClass.simpleName}"
                                    AppLog.e("PushDialog", "刷新推送地址失败", it)
                                }
                        },
                    )
                    PrimaryButton(text = "关闭", onClick = onDismiss)
                }
            }
        }
    }
}

/** 用 ZXing 把地址画成黑白位图（与 TVBox `QRCodeGen` 同样的做法）。 */
private fun generateQr(text: String, size: Int = 560): Bitmap? = runCatching {
    val matrix = QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, size, size)
    val width = matrix.width
    val height = matrix.height
    val pixels = IntArray(width * height)
    for (y in 0 until height) {
        val offset = y * width
        for (x in 0 until width) {
            pixels[offset + x] = if (matrix[x, y]) 0xFF000000.toInt() else 0xFFFFFFFF.toInt()
        }
    }
    Bitmap.createBitmap(pixels, width, height, Bitmap.Config.ARGB_8888)
}.getOrNull()
