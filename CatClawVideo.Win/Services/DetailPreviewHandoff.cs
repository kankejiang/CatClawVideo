namespace CatClawVideo.Win.Services;

/// <summary>
/// 全屏播放页返回影片详情时交给小窗预览的现场：同一个 mpv + 同一个 MpvHost，
/// 不 stop / destroy / 重新 load。是否继续播放完全沿用播放页返回当下的暂停状态。
/// </summary>
public sealed class DetailPreviewHandoff
{
    public required PlayerRequest Request { get; init; }
    public required MpvHost Mpv { get; init; }
    public PlayInfoDto? Info { get; init; }
    public bool Paused { get; init; }
    public bool Eof { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
}
