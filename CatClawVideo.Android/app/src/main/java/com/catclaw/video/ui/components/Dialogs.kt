package com.catclaw.video.ui.components

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space

/**
 * 确认弹窗。
 *
 * <p>只用于「会丢数据」的动作（清空历史、移除收藏），普通提示一律走 Snackbar：
 * 弹窗打断操作，必须配得上它的代价。</p>
 *
 * <p>按钮顺序固定：左取消（次要）、右确认（主/危险），与 Android 系统习惯一致。</p>
 */
@Composable
fun CatClawConfirmDialog(
    title: String,
    message: String,
    confirmText: String,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
    destructive: Boolean = false,
    dismissText: String = "取消",
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(Radius.lg),
        containerColor = CatClaw.colors.surface,
        titleContentColor = CatClaw.colors.textPrimary,
        textContentColor = CatClaw.colors.textSecondary,
        title = {
            Text(text = title, style = MaterialTheme.typography.titleMedium)
        },
        text = {
            Text(
                text = message,
                style = MaterialTheme.typography.bodyMedium,
                color = CatClaw.colors.textSecondary,
            )
        },
        confirmButton = {
            if (destructive) {
                DangerButton(text = confirmText, onClick = onConfirm)
            } else {
                PrimaryButton(text = confirmText, onClick = onConfirm)
            }
        },
        dismissButton = {
            SecondaryButton(text = dismissText, onClick = onDismiss)
        },
        tonalElevation = 0.dp,
    )
}
