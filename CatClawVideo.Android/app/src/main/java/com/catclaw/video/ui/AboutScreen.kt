package com.catclaw.video.ui

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.widget.Toast
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.catclaw.video.BuildConfig
import com.catclaw.video.R
import com.catclaw.video.ui.components.AppUpdateDialog
import com.catclaw.video.ui.components.rememberAppUpdateCenter
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawColors
import java.util.Calendar
import kotlinx.coroutines.launch

/** 与猫爪音乐同源的关于页链接与版权信息，仓库/许可地址指向猫爪影视自身。 */
internal object AboutMeta {
    const val LICENSE_URL = "https://github.com/kankejiang/CatClawVideo/blob/master/LICENSE"
    const val GROUP_URL = "https://qm.qq.com/q/Fhu3IEzqa4"
    const val QQ_CHANNEL_URL = "https://pd.qq.com/s/5jcvxut102?b=5"
    const val REPO_URL = "https://github.com/kankejiang/CatClawVideo"

    fun versionName(): String = "v${BuildConfig.VERSION_NAME}"

    fun copyright(year: Int = Calendar.getInstance().get(Calendar.YEAR)): String =
        "© 2024-%d CatClawVideo. All rights reserved.".format(year)
}

/**
 * 关于页 —— 直接复用猫爪音乐 2.2.7 的 AboutScreen 版式与交互：
 * 纯排版主体（应用名 / 版本 / 标语）、iOS 分组信息卡、检查更新行、打赏入口与收款码弹窗。
 * 仅把主题适配到影视的影院暗色令牌，更新入口复用影视既有的 AppUpdateCenter。
 */
@Composable
fun AboutScreen(onBack: () -> Unit) {
    val colors = CatClaw.colors
    val context = LocalContext.current
    val update = rememberAppUpdateCenter()
    var licensesOpen by remember { mutableStateOf(false) }
    var rewardOpen by remember { mutableStateOf(false) }
    if (licensesOpen) {
        OpenSourceLicensesScreen(onBack = { licensesOpen = false })
        return
    }
    val version = AboutMeta.versionName()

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
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 18.dp),
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth().padding(top = 10.dp),
            ) {
                AboutBackTile(onBack = onBack, description = stringResource(R.string.GoBack))
                Spacer(Modifier.width(12.dp))
                Text(
                    stringResource(R.string.About),
                    fontSize = 22.sp,
                    fontWeight = FontWeight.Bold,
                    color = colors.textPrimary,
                )
            }

            // 主体：纯排版，不放头像——大字号应用名 + 版本号 + 一句标语。
            Column(
                modifier = Modifier.fillMaxWidth().padding(top = 26.dp, bottom = 4.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = stringResource(R.string.app_name),
                    fontSize = 30.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = (-0.8).sp,
                    color = colors.textPrimary,
                )
                Text(
                    text = version,
                    fontSize = 13.sp,
                    letterSpacing = 0.3.sp,
                    color = colors.textSecondary,
                    modifier = Modifier.padding(top = 6.dp),
                )
                Text(
                    text = stringResource(R.string.about_tagline),
                    fontSize = 12.5.sp,
                    lineHeight = 19.sp,
                    textAlign = TextAlign.Center,
                    color = colors.textSecondary,
                    modifier = Modifier.padding(top = 16.dp, start = 12.dp, end = 12.dp),
                )
            }

            // 信息卡：左标签 / 右值 / 发丝分隔线 + 可点链接行。
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 22.dp)
                    .aboutGlass(colors, corner = 22),
            ) {
                AboutInfoRow(
                    label = stringResource(R.string.about_version),
                    value = version,
                    colors = colors,
                    first = true,
                )
                AboutInfoRow(
                    label = stringResource(R.string.about_runtime),
                    value = stringResource(R.string.about_edition) + " · Android " +
                        Build.VERSION.RELEASE + " (SDK " + Build.VERSION.SDK_INT + ")",
                    colors = colors,
                )
                AboutInfoRow(
                    label = stringResource(R.string.about_package),
                    value = context.packageName,
                    colors = colors,
                )
                AboutLinkRow(stringResource(R.string.about_license), colors) {
                    openAboutUrl(context, AboutMeta.LICENSE_URL)
                }
                AboutLinkRow(stringResource(R.string.licenses_title), colors) { licensesOpen = true }
                AboutLinkRow(stringResource(R.string.about_group), colors) {
                    openAboutUrl(context, AboutMeta.GROUP_URL)
                }
                AboutLinkRow(stringResource(R.string.about_qq_channel), colors) {
                    openAboutUrl(context, AboutMeta.QQ_CHANNEL_URL)
                }
                AboutLinkRow("GitHub", colors) { openAboutUrl(context, AboutMeta.REPO_URL) }
            }

            // 更新卡：一行入口 + 一行状态；失败只显示暂时连不上，重试即可。
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 12.dp)
                    .aboutGlass(colors, corner = 22),
            ) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(enabled = !update.checking) { update.onAboutRowClick() }
                        .padding(horizontal = 16.dp, vertical = 15.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = stringResource(R.string.about_check_update),
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Medium,
                        color = colors.textPrimary,
                    )
                    Spacer(Modifier.weight(1f))
                    val info = update.info
                    val highlight = update.hasUpdate || update.downloading || update.downloadedFile != null
                    val status = when {
                        update.checking -> stringResource(R.string.about_checking)
                        update.downloading || update.downloadedFile != null -> update.rowValue
                        update.hasUpdate -> stringResource(R.string.about_new_version, "v${info?.latestVersion.orEmpty()}")
                        update.error != null && info == null -> stringResource(R.string.about_unreachable)
                        info != null -> stringResource(R.string.about_up_to_date, version)
                        else -> "›"
                    }
                    Text(
                        text = status,
                        fontSize = if (status == "›") 18.sp else 12.sp,
                        color = if (highlight) colors.brand else colors.textSecondary,
                    )
                }
            }

            // 打赏入口：点击后弹窗选择微信 / 支付宝并展示对应收款码。
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 12.dp)
                    .aboutGlass(colors, corner = 22)
                    .clickable { rewardOpen = true }
                    .padding(horizontal = 16.dp, vertical = 15.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.about_reward_title),
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Medium,
                            color = colors.textPrimary,
                        )
                        Text(
                            text = stringResource(R.string.about_reward_hint),
                            fontSize = 11.5.sp,
                            color = colors.textSecondary,
                            modifier = Modifier.padding(top = 4.dp),
                        )
                    }
                    Spacer(Modifier.width(12.dp))
                    Text("›", fontSize = 18.sp, color = colors.textSecondary)
                }
            }

            Text(
                text = AboutMeta.copyright(),
                fontSize = 11.sp,
                color = colors.textSecondary.copy(alpha = 0.7f),
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth().padding(top = 24.dp, bottom = 28.dp),
            )
        }
    }

    AppUpdateDialog(update)
    if (rewardOpen) {
        RewardDialog(onDismiss = { rewardOpen = false })
    }
}

internal fun openAboutUrl(context: Context, url: String) {
    runCatching {
        context.startActivity(
            Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        )
    }
}

/** 与猫爪音乐 glassCard 相同的着色玻璃配方，色值取影视当前主题令牌。 */
internal fun Modifier.aboutGlass(colors: CatClawColors, corner: Int = 22): Modifier {
    val shape = RoundedCornerShape(corner.dp)
    val ink = colors.textPrimary
    return this
        .clip(shape)
        .background(ink.copy(alpha = 0.10f))
        .border(1.dp, ink.copy(alpha = 0.16f), shape)
}

/** 复用猫爪音乐 BackTile 的玻璃返回方块；箭头图标取影视现有 Compose 图标库。 */
@Composable
internal fun AboutBackTile(onBack: () -> Unit, description: String? = null) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(14.dp)
    Box(
        modifier = Modifier
            .size(44.dp)
            .clip(shape)
            .background(colors.textPrimary.copy(alpha = 0.10f))
            .border(1.dp, colors.textPrimary.copy(alpha = 0.16f), shape)
            .clickable(onClickLabel = description) { onBack() },
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = Icons.AutoMirrored.Filled.ArrowBack,
            contentDescription = description,
            tint = colors.textPrimary,
            modifier = Modifier.size(22.dp),
        )
    }
}

/** 信息卡里的「左标签 / 右值」，首行不画顶部发丝线。 */
@Composable
private fun AboutInfoRow(
    label: String,
    value: String,
    colors: CatClawColors,
    first: Boolean = false,
) {
    AboutHairline(colors = colors, visible = !first)
    Row(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(text = label, fontSize = 13.sp, color = colors.textSecondary)
        Spacer(Modifier.weight(1f))
        Text(
            text = value,
            fontSize = 13.sp,
            color = colors.textPrimary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(start = 12.dp),
        )
    }
}

/** 信息卡里的可点项，右侧一个排版箭头。 */
@Composable
private fun AboutLinkRow(
    label: String,
    colors: CatClawColors,
    onClick: () -> Unit,
) {
    AboutHairline(colors = colors, visible = true)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(text = label, fontSize = 13.sp, color = colors.textPrimary)
        Spacer(Modifier.weight(1f))
        Text("›", fontSize = 17.sp, color = colors.textSecondary)
    }
}

/** 0.5dp 发丝线：与猫爪音乐相同的「用线不用阴影」分隔方式。 */
@Composable
internal fun AboutHairline(colors: CatClawColors, visible: Boolean) {
    if (!visible) return
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .padding(start = 16.dp)
            .height(0.5.dp)
            .background(colors.textSecondary.copy(alpha = 0.14f)),
    )
}

/**
 * 打赏弹窗（直接移植自猫爪音乐 2.2.7）：
 * 先选微信 / 支付宝，再在同一面板展示对应收款码，可切换；底部可保存原图或关闭。
 */
@Composable
private fun RewardDialog(onDismiss: () -> Unit) {
    val colors = CatClaw.colors
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var selected by remember { mutableStateOf<RewardQr?>(null) }
    var saving by remember { mutableStateOf(false) }
    var saved by remember { mutableStateOf(false) }
    val ink = colors.textPrimary
    val secondary = colors.textSecondary

    Dialog(
        onDismissRequest = { if (!saving) onDismiss() },
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.52f))
                .clickable(enabled = !saving, onClick = onDismiss)
                .systemBarsPadding()
                .padding(horizontal = 20.dp, vertical = 14.dp),
            contentAlignment = Alignment.Center,
        ) {
            val shape = RoundedCornerShape(28.dp)
            val qrHeight = (maxHeight * 0.48f).coerceIn(190.dp, 340.dp)
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .widthIn(max = 380.dp)
                    .heightIn(max = maxHeight)
                    .clip(shape)
                    .background(colors.background.copy(alpha = 0.98f))
                    .border(1.dp, ink.copy(alpha = 0.14f), shape)
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null,
                        onClick = {},
                    )
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 18.dp, vertical = 16.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.about_reward_title),
                            fontSize = 19.sp,
                            fontWeight = FontWeight.Bold,
                            color = ink,
                        )
                        Text(
                            text = stringResource(R.string.reward_dialog_hint),
                            fontSize = 12.sp,
                            color = secondary,
                            modifier = Modifier.padding(top = 3.dp),
                        )
                    }
                    Box(
                        modifier = Modifier
                            .size(36.dp)
                            .clip(CircleShape)
                            .clickable(enabled = !saving, onClick = onDismiss),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text("✕", fontSize = 18.sp, color = secondary)
                    }
                }
                Spacer(Modifier.height(16.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    RewardQr.entries.forEach { qr ->
                        RewardProviderButton(
                            qr = qr,
                            selected = selected == qr,
                            enabled = !saving,
                            modifier = Modifier.weight(1f),
                            onClick = {
                                selected = qr
                                saved = false
                            },
                        )
                    }
                }
                selected?.let { qr ->
                    Spacer(Modifier.height(14.dp))
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(qrHeight)
                            .clip(RoundedCornerShape(18.dp))
                            .background(Color.White)
                            .padding(8.dp),
                        contentAlignment = Alignment.Center,
                    ) {
                        Image(
                            painter = painterResource(qr.imageRes),
                            contentDescription = stringResource(qr.contentDescriptionRes),
                            contentScale = ContentScale.Fit,
                            modifier = Modifier.fillMaxSize(),
                        )
                    }
                    Spacer(Modifier.height(14.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(12.dp),
                    ) {
                        RewardActionButton(
                            label = if (saving) stringResource(R.string.reward_qr_saving) else stringResource(R.string.reward_qr_save),
                            primary = true,
                            enabled = !saving,
                            modifier = Modifier.weight(1f),
                            onClick = {
                                if (saving) return@RewardActionButton
                                saving = true
                                saved = false
                                scope.launch {
                                    val ok = saveRewardQr(context.applicationContext, qr)
                                    saving = false
                                    saved = ok
                                    Toast.makeText(
                                        context.applicationContext,
                                        context.getString(if (ok) R.string.reward_qr_saved else R.string.reward_qr_save_failed),
                                        Toast.LENGTH_SHORT,
                                    ).show()
                                }
                            },
                        )
                        RewardActionButton(
                            label = stringResource(R.string.reward_qr_close),
                            primary = false,
                            enabled = !saving,
                            modifier = Modifier.weight(1f),
                            onClick = onDismiss,
                        )
                    }
                    if (saved) {
                        Text(
                            text = stringResource(R.string.reward_qr_saved),
                            fontSize = 12.sp,
                            color = colors.brand,
                            modifier = Modifier.padding(top = 10.dp),
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun RewardProviderButton(
    qr: RewardQr,
    selected: Boolean,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val ink = CatClaw.colors.textPrimary
    val shape = RoundedCornerShape(16.dp)
    Row(
        modifier = modifier
            .height(46.dp)
            .clip(shape)
            .background(ink.copy(alpha = if (selected) 0.18f else 0.06f))
            .border(1.dp, ink.copy(alpha = if (selected) 0.45f else 0.14f), shape)
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        Box(
            modifier = Modifier
                .size(8.dp)
                .clip(CircleShape)
                .background(if (qr == RewardQr.WeChat) Color(0xFF07C160) else Color(0xFF1677FF)),
        )
        Spacer(Modifier.width(8.dp))
        Text(
            text = stringResource(qr.labelRes),
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            color = ink.copy(alpha = if (enabled) 1f else 0.45f),
        )
    }
}

@Composable
private fun RewardActionButton(
    label: String,
    primary: Boolean,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val ink = CatClaw.colors.textPrimary
    val shape = RoundedCornerShape(999.dp)
    Box(
        modifier = modifier
            .height(46.dp)
            .clip(shape)
            .background(if (primary) ink.copy(alpha = if (enabled) 0.18f else 0.06f) else Color.Transparent)
            .border(1.dp, ink.copy(alpha = if (primary) 0.34f else 0.16f), shape)
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = label,
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            color = ink.copy(alpha = if (enabled) 1f else 0.45f),
        )
    }
}
