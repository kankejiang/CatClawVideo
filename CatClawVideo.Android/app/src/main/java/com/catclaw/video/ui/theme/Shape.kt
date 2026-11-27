package com.catclaw.video.ui.theme

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Shapes
import androidx.compose.ui.unit.dp

/**
 * 设计令牌 · 形状。
 *
 * <p>层级原则：越大的容器圆角越大（卡片 14 &lt; 弹层 20 &lt; 大图 28），
 * 小控件（芯片、按钮）统一走胶囊或 10dp，避免出现「圆角大小随机」的观感。</p>
 */
val CatClawShapes = Shapes(
    extraSmall = RoundedCornerShape(Radius.xs),
    small = RoundedCornerShape(Radius.sm),
    medium = RoundedCornerShape(Radius.md),
    large = RoundedCornerShape(Radius.lg),
    extraLarge = RoundedCornerShape(Radius.xl),
)

/** 常用形状快捷方式（组件内部用，避免各处 new RoundedCornerShape）。 */
object CatClawShape {
    val chip = RoundedCornerShape(Radius.pill)
    val button = RoundedCornerShape(Radius.md)
    val card = RoundedCornerShape(Radius.md)
    val poster = RoundedCornerShape(Radius.sm)
    val sheet = RoundedCornerShape(topStart = Radius.lg, topEnd = Radius.lg)
    val image = RoundedCornerShape(Radius.lg)
}
