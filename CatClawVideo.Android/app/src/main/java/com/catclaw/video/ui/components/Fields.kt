package com.catclaw.video.ui.components

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Clear
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Space

/**
 * 文本输入。
 *
 * <p>Material 默认的描边输入框在暗色下几乎看不见边界，这里把「未聚焦描边」
 * 固定为发丝线、「聚焦描边」固定为品牌色（1.5dp），并统一容器为 surface —— 
 * 表单在暗色主题里才像一块可以点的区域，而不是一行浮动文字。</p>
 *
 * <p>错误态：描边变 danger、底部出现 errorText；helperText 只在无错误时显示。</p>
 */
@Composable
fun CatClawTextField(
    value: String,
    onValueChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    label: String? = null,
    placeholder: String? = null,
    leadingIcon: ImageVector? = null,
    singleLine: Boolean = true,
    enabled: Boolean = true,
    isError: Boolean = false,
    errorText: String? = null,
    helperText: String? = null,
    keyboardOptions: KeyboardOptions = KeyboardOptions.Default,
    keyboardActions: KeyboardActions = KeyboardActions.Default,
    focusRequester: androidx.compose.ui.focus.FocusRequester? = null,
    trailing: (@Composable () -> Unit)? = null,
) {
    val colors = CatClaw.colors
    androidx.compose.foundation.layout.Column(modifier = modifier) {
        OutlinedTextField(
            value = value,
            onValueChange = onValueChange,
            modifier = Modifier
                .fillMaxWidth()
                .then(
                    if (focusRequester != null) {
                        Modifier.focusRequester(focusRequester)
                    } else {
                        Modifier
                    }
                ),
            enabled = enabled,
            singleLine = singleLine,
            isError = isError,
            shape = CatClawShape.button,
            textStyle = MaterialTheme.typography.bodyLarge,
            label = label?.let { { Text(it, style = MaterialTheme.typography.labelMedium) } },
            placeholder = placeholder?.let {
                { Text(it, style = MaterialTheme.typography.bodyMedium, color = colors.textTertiary) }
            },
            leadingIcon = leadingIcon?.let {
                {
                    Icon(
                        it,
                        contentDescription = null,
                        tint = if (isError) colors.danger else colors.textTertiary,
                        modifier = Modifier.size(18.dp),
                    )
                }
            },
            trailingIcon = trailing,
            keyboardOptions = keyboardOptions,
            keyboardActions = keyboardActions,
            colors = OutlinedTextFieldDefaults.colors(
                focusedTextColor = colors.textPrimary,
                unfocusedTextColor = colors.textPrimary,
                disabledTextColor = colors.textTertiary,
                focusedContainerColor = colors.surface,
                unfocusedContainerColor = colors.surface,
                disabledContainerColor = colors.surface.copy(alpha = 0.6f),
                errorContainerColor = colors.surface,
                cursorColor = colors.brand,
                focusedBorderColor = colors.brand,
                unfocusedBorderColor = colors.hairline,
                disabledBorderColor = colors.hairline,
                errorBorderColor = colors.danger,
                focusedLabelColor = colors.brand,
                unfocusedLabelColor = colors.textTertiary,
                errorLabelColor = colors.danger,
            ),
        )
        val hint = errorText ?: helperText
        if (!hint.isNullOrBlank()) {
            Text(
                text = hint,
                style = MaterialTheme.typography.labelSmall,
                color = if (errorText != null) colors.danger else colors.textTertiary,
                modifier = Modifier.padding(start = Space.md, top = Space.xs),
            )
        }
    }
}

/**
 * 搜索框：左侧放大镜、有内容时右侧出现清除；回车即搜。
 * 与 [CatClawTextField] 的区别是它没有 label（搜索场景不需要第二行文字）。
 */
@Composable
fun SearchField(
    value: String,
    onValueChange: (String) -> Unit,
    onSearch: () -> Unit,
    modifier: Modifier = Modifier,
    placeholder: String = "搜索片名、演员",
    enabled: Boolean = true,
    loading: Boolean = false,
    focusRequester: FocusRequester? = null,
) {
    CatClawTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = modifier,
        placeholder = placeholder,
        leadingIcon = Icons.Default.Search,
        enabled = enabled,
        focusRequester = focusRequester,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { onSearch() }),
        trailing = {
            when {
                loading -> CircularProgressIndicator(
                    modifier = Modifier.size(18.dp),
                    strokeWidth = 2.dp,
                    color = CatClaw.colors.textTertiary,
                )
                value.isNotEmpty() -> IconButton(onClick = { onValueChange("") }) {
                    Icon(
                        Icons.Default.Clear,
                        contentDescription = "清空",
                        tint = CatClaw.colors.textTertiary,
                        modifier = Modifier.size(18.dp),
                    )
                }
            }
        },
    )
}
