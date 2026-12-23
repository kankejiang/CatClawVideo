package com.catclaw.video.ui

/**
 * 详情页竖屏「大窗 ↔ 悬浮小窗」的判定规则（纯函数，方便 JVM 单测）。
 *
 * <p>竖屏详情页的播放窗口不再放在 LazyGrid 里当普通项（滚出屏幕就会被回收、顺带 release 播放器）：
 * 它常驻在列表之上的浮层里。向上滑动浏览选集、窗口滚出超过一半时，窗口缩到右上角继续播放；
 * 滑回顶部自动放大回原位；点小窗回到顶部；把小窗拖走则停止并释放播放器（不是暂停）。</p>
 */
internal object DetailMiniPlayerRules {
    /** 播放窗口向上滚出自身高度的这个比例后，缩成悬浮小窗。 */
    const val ENTER_FRACTION: Float = 0.5f

    /** 小窗拖动超过这个距离（dp）即视为「滑走」，停止播放。 */
    const val DISMISS_DP: Float = 72f

    /** 小窗宽度占屏宽的比例，并限制在 [MIN_WIDTH_DP, MAX_WIDTH_DP]。 */
    private const val WIDTH_FRACTION: Float = 0.44f
    private const val MIN_WIDTH_DP: Float = 148f
    private const val MAX_WIDTH_DP: Float = 220f

    /**
     * 播放窗口是否已经向上滚出到该缩成小窗。
     *
     * @param firstVisibleItemIndex 列表第一个可见项下标（0 = 播放窗口的占位项）
     * @param firstVisibleItemScrollOffset 第一个可见项已向上滚动的像素
     * @param playerHeightPx 播放窗口占位项的高度（像素）；<= 0 表示尚未测量
     */
    fun isScrolledPastPlayer(
        firstVisibleItemIndex: Int,
        firstVisibleItemScrollOffset: Int,
        playerHeightPx: Int,
    ): Boolean {
        if (playerHeightPx <= 0) return false
        if (firstVisibleItemIndex < 0) return false
        if (firstVisibleItemIndex > 0) return true
        return firstVisibleItemScrollOffset > playerHeightPx * ENTER_FRACTION
    }

    /** 小窗拖动位移（像素）是否已达到滑走阈值。 */
    fun shouldDismiss(dragDistancePx: Float, thresholdPx: Float): Boolean =
        dragDistancePx >= thresholdPx

    /** 小窗宽度（dp）：屏宽的 44%，限制在 148–220dp。 */
    fun miniWidthDp(screenWidthDp: Float): Float =
        (screenWidthDp * WIDTH_FRACTION).coerceIn(MIN_WIDTH_DP, MAX_WIDTH_DP)

    /** 小窗高度（dp）：按 16:9 横屏比例（与列表大窗默认框一致）。 */
    fun miniHeightDp(screenWidthDp: Float): Float = miniWidthDp(screenWidthDp) * 9f / 16f
}