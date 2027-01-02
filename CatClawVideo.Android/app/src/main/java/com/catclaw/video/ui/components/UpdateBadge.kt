package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** 更新提醒红点：数字超 99 显示 99+。 */
@Composable
fun UpdateCountBadge(
    count: Int,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
    text: String? = null,
) {
    if (count <= 0 && text == null) return
    val label = text ?: if (count > 99) "99+" else count.toString()
    Box(
        modifier = modifier
            .height(if (compact) 15.dp else 18.dp)
            .widthIn(min = if (compact) 15.dp else 18.dp)
            .clip(RoundedCornerShape(999.dp))
            .background(Color(0xFFE5484D))
            .padding(horizontal = if (compact) 4.dp else 6.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = label,
            color = Color.White,
            fontSize = if (compact) 9.sp else 10.sp,
            lineHeight = if (compact) 11.sp else 12.sp,
            fontWeight = FontWeight.Bold,
            maxLines = 1,
        )
    }
}