using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CatClawVideo.Win.Services;

/// <summary>悬浮窗需要的「当前影片/集」快照。</summary>
/// <param name="Index">当前集下标（0 开始）。</param>
/// <param name="Count">当前线路的总集数。</param>
/// <param name="Names">每集显示名，用于选集菜单。</param>
public sealed record FloatingEpisodeState(int Index, int Count, IReadOnlyList<string> Names);

/// <summary>
/// 悬浮窗与详情页之间的绑定。
///
/// <p>悬浮窗只是「无边框播放器窗口」，但它自己不持有影片/线路/集数据 —— 那些还在详情页里，
/// 所以上一集/下一集/选集这类操作必须回调页面执行；页面里走的是「复用同一个 mpv 实例
/// 与 HWND」的切集路径，因此悬浮窗画面不会因为换集而黑屏。</p>
/// </summary>
public sealed class FloatingPlayerBinding
{
    /// <summary>读取当前集状态（每次调用都实时读，因为连播会让集号变化）。</summary>
    public required Func<FloatingEpisodeState> EpisodeState { get; init; }

    /// <summary>切到指定集（下标从 0 开始）；完成（成功或失败）后返回，悬浮窗据此恢复按钮。</summary>
    public required Func<int, Task> PlayEpisode { get; init; }
}
