using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 影片详情页内嵌小窗播放（对齐 Android DetailScreen 的 DetailPlayer）：
/// - 默认展示封面 + 中央播放键，不自动解析、不自动起播；
/// - 点播放/选集后先经 <see cref="RealCatalogService.ResolvePlayAsync"/> 解析本站线路，
///   再用独立 <see cref="MpvHost"/> 把 mpv 画面嵌进 PreviewVideoHost（小窗只占页面首屏左侧）；
/// - 顶部信息条 / 底部控制条在 mpv HWND 区域之外，始终可点击；
/// - 右下全屏把已解析的 <see cref="PlayInfoDto"/> 与当前进度交给 PlayerPage，不再重打一次 playerContent；
/// - 离页/换片/换线时停止并释放内嵌播放器；滚动到小窗完全离开视口时临时隐藏 HWND 防止浮到其他 UI 上。
/// </summary>
public sealed partial class DetailPage
{
    private MpvHost? _previewMpv;
    private DispatcherTimer? _previewTimer;
    private PlayInfoDto? _previewInfo;
    private string _previewKey = "";
    private bool _previewCoreReady;
    private bool _previewActive;
    private bool _previewResolving;
    private bool _previewPaused = true;
    private bool _previewEof;
    private bool _previewAutoNextPending;
    private bool _previewEofNotified;
    private bool _previewHasError;
    private bool _previewTickBusy;
    private bool _previewSuppressSeek;
    private bool _previewHandedOff;
    private bool _previewFloating;
    private bool _previewTabVisible = true;
    /// <summary>页面是否仍在导航栈里；离开后悬浮窗的回调不能再碰页面控件。</summary>
    private bool _pageAlive = true;
    private int _previewGeneration;
    private FloatingPlayerWindow? _floatingPlayerWindow;
    private bool _floatingSwitchBusy;
    private DoubleClickHook? _previewDoubleClick;
    private DateTime _previewLastHistory = DateTime.MinValue;
    private double _previewPosition;
    private double _previewDuration;

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _pageAlive = false;
        // 悬浮窗正在播时**不关它**：把窗口与 mpv 宿主移交给进程级持有者，
        // 切到别的 tab 继续播。以前这里直接 CloseFloating()，关闭回调会把 mpv
        // 宿主 Reparent 回主窗口并 SetVisible(true)，于是在新页面上盖出一块黑屏。
        var detachedFloating = false;
        if (_floatingPlayerWindow is not null)
        {
            detachedFloating = _previewFloating;
            if (detachedFloating)
            {
                FloatingPlayback.MarkDetached();
            }
            else
            {
                _floatingPlayerWindow.CloseFloating();
            }
            _floatingPlayerWindow = null;
            _previewFloating = false;
        }
        if (detachedFloating)
        {
            // 关键顺序：先把页面与宿主的关联全部断开，再做任何会触发重排的动作。
            // 否则 CancelCrossSourceSearch 引起的布局变化会让 PageScroll_ViewChanged 认为
            // 「已经不在悬浮」，顺手把共享的 mpv HWND 隐藏 —— 悬浮窗就整块黑了。
            _pageAlive = false;
            _previewFloating = false;
            _previewActive = false;
            _previewCoreReady = false;
            _previewResolving = false;
            _previewPaused = true;
            _previewGeneration++;
            _previewTimer?.Stop();
            _ = SavePreviewHistoryAsync(force: true);
            _previewMpv = null;
        }
        _previewDoubleClick?.Dispose();
        _previewDoubleClick = null;
        _crossLeaving = true;
        CancelCrossSourceSearch(closeOverlay: true);
        var handoff = _previewHandedOff;
        _previewHandedOff = false;
        if (detachedFloating)
        {
            // 播放器与宿主已交给 FloatingPlayback：不再走 StopPreview（会 player.destroy）
        }
        else
        {
            // 交接给全屏时不能 player.destroy：PlayerPage 会 player.create 接管并销毁旧例，避免双杀/黑屏。
            StopPreview(resetUi: false, handoff: handoff);
        }
        base.OnNavigatedFrom(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PreviewWinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out PreviewWinRect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private void EnsurePreviewDoubleClickHook()
    {
        if (_previewDoubleClick is not null)
        {
            return;
        }
        // 双击小窗画面 → 全屏播放（等价右下角全屏按钮）。mpv 子窗盖住画面，XAML 收不到 DoubleTapped。
        _previewDoubleClick = new DoubleClickHook(IsPreviewPicturePoint, DispatcherQueue,
            () => PreviewFullButton_Click(this, new RoutedEventArgs()));
    }

    private bool IsPreviewPicturePoint(int screenX, int screenY)
    {
        if (!_previewActive || !_previewCoreReady || _previewMpv is null)
        {
            return false;
        }
        var hwnd = _previewMpv.Hwnd;
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var rect))
        {
            return false;
        }
        return screenX >= rect.Left && screenX < rect.Right && screenY >= rect.Top && screenY < rect.Bottom;
    }

    private void ResetPreviewOnNavigate()
    {
        _previewHandedOff = false;
        StopPreview(resetUi: false);
        _previewInfo = null;
        _previewKey = "";
        _previewPosition = 0;
        _previewDuration = 0;
        _previewPaused = true;
        _previewEof = false;
        _previewHasError = false;
        ResetPreviewVisual();
    }

    /// <summary>
    /// 接管全屏播放页交回的同一条 mpv 会话：只把 MpvHost 重绑到详情小窗区域。
    /// 不 stop/create/load，因此返回时正在播就继续播，已暂停就保持暂停并停在同一位置。
    /// </summary>
    private void AdoptPreviewHandoff(DetailPreviewHandoff handoff)
    {
        var previousHost = _previewMpv;
        _previewMpv = handoff.Mpv;
        if (previousHost is not null && !ReferenceEquals(previousHost, _previewMpv))
        {
            try { previousHost.Dispose(); } catch { }
        }
        MpvHost.OnlyKeep(_previewMpv);
        _previewInfo = handoff.Info;
        var lineIdx = _film.PlayLines.Count > 0
            ? Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1)
            : 0;
        var epIdx = Math.Max(0, _episode - 1);
        if (_film.PlayLines.Count > 0 && lineIdx < _film.PlayLines.Count &&
            _film.PlayLines[lineIdx].Episodes.Count > 0)
        {
            epIdx = Math.Clamp(epIdx, 0, _film.PlayLines[lineIdx].Episodes.Count - 1);
        }
        _previewGeneration++;
        _previewKey = $"{lineIdx}|{epIdx}";
        _previewActive = true;
        _previewCoreReady = true;
        _previewResolving = false;
        _previewHasError = false;
        _previewPaused = handoff.Paused;
        _previewEof = handoff.Eof;
        _previewPosition = handoff.Position;
        _previewDuration = handoff.Duration;
        _previewLastHistory = DateTime.MinValue;
        _previewTickBusy = false;
        _detailLoading = false;

        BackdropImage.Visibility = Visibility.Collapsed;
        PreviewScrim.Visibility = Visibility.Collapsed;
        PosterChip.Visibility = Visibility.Collapsed;
        PreviewBigPlay.Visibility = Visibility.Collapsed;
        PreviewLoading.Visibility = Visibility.Collapsed;
        PreviewLoadingRing.IsActive = false;
        PreviewErrorBox.Visibility = Visibility.Collapsed;
        PreviewVideoHost.Visibility = Visibility.Visible;
        PreviewSeekSlider.IsEnabled = true;
        _previewSuppressSeek = true;
        PreviewSeekSlider.Maximum = Math.Max(1, _previewDuration);
        PreviewSeekSlider.Value = Math.Clamp(_previewPosition, 0, Math.Max(1, _previewDuration));
        _previewSuppressSeek = false;
        PreviewCurTime.Text = FormatPreviewTime(_previewPosition);
        PreviewDurTime.Text = FormatPreviewTime(_previewDuration);
        PreviewPlayIcon.Glyph = _previewPaused ? "\uE768" : "\uE769";
        UpdatePreviewMetaText();
        try
        {
            PageScroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        catch
        {
        }
        _previewMpv.Rebind(PreviewVideoHost);
        var adoptedHost = _previewMpv;
        // 等窗口 presenter / 布局稳定后一次性把宿主窗口放到小窗位置（中途不 resize 宿主），
        // 避免 mpv 渲染子窗口在过渡尺寸中被销毁。
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(120);
            if (ReferenceEquals(_previewMpv, adoptedHost))
            {
                adoptedHost.SetLayoutSuspended(false);
                adoptedHost.SetVisible(_previewTabVisible);
                try
                {
                    AppServices.Core.Call("player.set", new JsonObject { ["name"] = "wid", ["value"] = adoptedHost.Hwnd.ToInt64() });
                }
                catch { }
            }
        });
        StartPreviewTimer();
        UpdatePlaybackButtonsAvailability();
    }

    /// <summary>ShowFilm 收尾：保持正在播放/解析/错误现场，只在空闲时刷新封面元信息。</summary>
    private void OnFilmShownForPreview()
    {
        if (_previewActive || _previewResolving || _previewHasError)
        {
            return;
        }
        ResetPreviewVisual();
    }

    private void ResetPreviewVisual()
    {
        if (PreviewVideoHost is null)
        {
            return;
        }
        PreviewVideoHost.Visibility = Visibility.Collapsed;
        BackdropImage.Visibility = Visibility.Visible;
        PreviewScrim.Visibility = Visibility.Visible;
        PosterChip.Visibility = PosterImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        PreviewBigPlay.Visibility = Visibility.Visible;
        PreviewBigPlayIcon.Glyph = "\uE768";
        PreviewLoading.Visibility = Visibility.Collapsed;
        PreviewLoadingRing.IsActive = false;
        PreviewErrorBox.Visibility = Visibility.Collapsed;
        PreviewErrorText.Text = "";
        PreviewPlayIcon.Glyph = "\uE768";
        PreviewCurTime.Text = "00:00";
        PreviewDurTime.Text = "00:00";
        _previewSuppressSeek = true;
        PreviewSeekSlider.Maximum = 1;
        PreviewSeekSlider.Value = 0;
        PreviewSeekSlider.IsEnabled = false;
        _previewSuppressSeek = false;
        PreviewMeta.Text = "小窗预览 · PREVIEW";
        UpdatePlaybackButtonsAvailability();
    }

    private void ShowPreviewLoading()
    {
        PreviewVideoHost.Visibility = Visibility.Collapsed;
        BackdropImage.Visibility = Visibility.Visible;
        PreviewScrim.Visibility = Visibility.Visible;
        PosterChip.Visibility = PosterImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        PreviewBigPlay.Visibility = Visibility.Collapsed;
        PreviewErrorBox.Visibility = Visibility.Collapsed;
        PreviewErrorText.Text = "";
        PreviewLoading.Visibility = Visibility.Visible;
        PreviewLoadingRing.IsActive = true;
        PreviewLoadingText.Text = "正在解析播放地址…";
        PreviewSeekSlider.IsEnabled = false;
        PreviewCurTime.Text = "00:00";
        PreviewDurTime.Text = "00:00";
        PreviewMeta.Text = $"正在解析 · {_film.SourceName}";
        UpdatePlaybackButtonsAvailability();
    }

    /// <summary>详情线路还没拉回来 / 当前线路没加载出来 / 正在解析时，播放按钮统一变灰不可点。</summary>
    private void UpdatePlaybackButtonsAvailability()
    {
        if (DetailPlayButton is null || PreviewPlayButton is null ||
            PreviewBigPlay is null || PreviewBigPlayIcon is null || PreviewPlayIcon is null)
        {
            return;
        }
        var hasLines = _film.PlayLines.Count > 0;
        var detailReady = !_detailLoading && hasLines;
        var previewReady = !_detailLoading && !_previewResolving && hasLines;

        DetailPlayButton.IsEnabled = detailReady;
        DetailPlayButton.Opacity = detailReady ? 1 : 0.45;

        PreviewPlayButton.IsEnabled = previewReady;
        PreviewPlayButton.Opacity = previewReady ? 1 : 0.45;
        PreviewPlayIcon.Foreground = previewReady
            ? (Brush)Application.Current.Resources["MediaPaperBrush"]
            : (Brush)Application.Current.Resources["MediaMutedBrush"];

        PreviewBigPlay.IsEnabled = previewReady;
        PreviewBigPlay.Opacity = previewReady ? 1 : 0.55;
        PreviewBigPlay.Background = previewReady
            ? (Brush)Application.Current.Resources["MediaPaperBrush"]
            : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xE6, 0x8E, 0x8A, 0x82));
        PreviewBigPlayIcon.Foreground = previewReady
            ? (Brush)Application.Current.Resources["DarkInkBrush"]
            : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x3F, 0x3D, 0x3A));
    }

    /// <summary>历史续播条目或失效封面加载失败时，收掉小海报占位，避免左侧出现一个空白相框。</summary>
    private void PosterImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        PosterChip.Visibility = Visibility.Collapsed;
    }

    private void ShowPreviewError(string message)
    {
        _previewHasError = true;
        _previewActive = false;
        _previewPaused = true;
        _previewCoreReady = false;
        PreviewVideoHost.Visibility = Visibility.Collapsed;
        BackdropImage.Visibility = Visibility.Visible;
        PreviewScrim.Visibility = Visibility.Visible;
        PosterChip.Visibility = PosterImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        PreviewBigPlay.Visibility = Visibility.Visible;
        PreviewBigPlayIcon.Glyph = "\uE768";
        PreviewLoading.Visibility = Visibility.Collapsed;
        PreviewLoadingRing.IsActive = false;
        PreviewErrorText.Text = ShortenPreview(message, 190);
        ToolTipService.SetToolTip(PreviewErrorText, message);
        PreviewErrorBox.Visibility = Visibility.Visible;
        PreviewPlayIcon.Glyph = "\uE768";
        PreviewSeekSlider.IsEnabled = false;
        PreviewMeta.Text = "小窗预览 · PREVIEW";
        UpdatePlaybackButtonsAvailability();
    }

    private static string ShortenPreview(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";

    private void StartPreviewTimer()
    {
        _previewTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _previewTimer.Tick -= PreviewTimer_Tick;
        _previewTimer.Tick += PreviewTimer_Tick;
        _previewTimer.Start();
    }

    private void StopPreview(bool resetUi, bool handoff = false)
    {
        _previewGeneration++;
        _previewTimer?.Stop();
        var wasActive = _previewActive;
        if (wasActive && !handoff)
        {
            _ = SavePreviewHistoryAsync(force: true);
        }
        // 只有本页确实持有预览会话时才去停全局 mpv。新 DetailPage 在 OnNavigatedTo 里会先跑
        // ResetPreviewOnNavigate() → 这里 —— 若不加判断，全屏页刚交接过来、还没接管的 mpv 会被当场
        // destroy 掉，接着又重新 create/load，表现为「退出全屏也重建播放器」（2027-01-02 trace 实证）。
        var ownsSession = !handoff && (wasActive || _previewCoreReady || _previewMpv is not null);
        _previewCoreReady = false;
        _previewActive = false;
        _previewResolving = false;
        _previewPaused = true;
        // 同 PlayerPage.StopMpv：先同步销毁 mpv（Rust 侧阻塞到 terminate_destroy 完成）再 Dispose 子窗口。
        if (ownsSession)
        {
            try
            {
                AppServices.Core.Call("player.stop");
                AppServices.Core.Call("player.destroy");
            }
            catch
            {
            }
        }
        if (handoff)
        {
            // 交接：宿主窗口所有权已经转给接手方（全屏页 / 悬浮窗），这里只断开引用，
            // **绝不能 Dispose** —— 否则接手方手里的 MpvHost 窗口已经被销毁（2027-01-02 全屏交接黑屏根因）。
            _previewMpv = null;
        }
        else
        {
            try
            {
                _previewMpv?.Dispose();
            }
            catch
            {
            }
            _previewMpv = null;
        }
        if (resetUi)
        {
            _previewHasError = false;
            ResetPreviewVisual();
        }
    }

    private async Task StartPreviewAsync()
    {
        if (_previewResolving)
        {
            return;
        }
        // 上一个影片的悬浮播放还开着（切走 tab 时会被移交出去）：先关掉，
        // 否则 player.create 会撞在一起，出现双实例 / 黑屏。
        FloatingPlayback.ShutdownIfDetached();
        var lineIdx = _film.PlayLines.Count > 0
            ? Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1)
            : 0;
        var epIdx = Math.Max(0, _episode - 1);
        if (_film.PlayLines.Count > 0 && _film.PlayLines[lineIdx].Episodes.Count > 0)
        {
            epIdx = Math.Clamp(epIdx, 0, _film.PlayLines[lineIdx].Episodes.Count - 1);
        }
        var key = $"{lineIdx}|{epIdx}";
        if (_previewActive && _previewCoreReady && _previewKey == key)
        {
            if (_previewPaused || _previewEof)
            {
                await SetPreviewPausedAsync(false);
            }
            return;
        }

        // 悬浮窗正在播时切集（含自动连播）：必须复用同一个 mpv 实例与 HWND。
        // 走 StopPreview 会 dispose 宿主，悬浮窗手里的子窗口当场消失 —— 表现就是黑屏。
        var reuseHost = _previewFloating && _previewMpv is not null && FloatingPlayback.IsActive;
        if (reuseHost)
        {
            _previewGeneration++;
            _previewTimer?.Stop();
            try
            {
                AppServices.Core.Call("player.stop");
            }
            catch
            {
            }
            _previewCoreReady = false;
            _previewActive = false;
            _previewPaused = true;
        }
        else
        {
            StopPreview(resetUi: false);
        }
        var gen = ++_previewGeneration;
        _previewKey = key;
        _previewAutoNextPending = false;
        _previewEofNotified = false;
        _previewInfo = null;
        _previewPosition = 0;
        _previewDuration = 0;
        _previewPaused = true;
        _previewEof = false;
        _previewHasError = false;
        _previewResolving = true;
        ShowPreviewLoading();

        PlayInfoDto? info = null;
        try
        {
            info = await RealCatalogService.ResolvePlayAsync(_film, lineIdx, epIdx);
        }
        catch (Exception ex)
        {
            info = new PlayInfoDto { Title = _film.Title, Note = ex.Message };
        }
        if (gen != _previewGeneration)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(info?.Url))
        {
            _previewResolving = false;
            ShowPreviewError(info?.Note ?? "片源没有返回可播放的地址");
            return;
        }

        var start = await ResolvePreviewStartAsync(lineIdx, epIdx);
        if (gen != _previewGeneration)
        {
            return;
        }
        _previewInfo = info;
        _previewPosition = start;

        // 小窗在页面首屏：从选集按钮滚下来点时，先把详情页滚回顶部再嵌入渲染 HWND。
        try
        {
            PageScroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        catch
        {
        }

        BackdropImage.Visibility = Visibility.Collapsed;
        PreviewScrim.Visibility = Visibility.Collapsed;
        PosterChip.Visibility = Visibility.Collapsed;
        PreviewBigPlay.Visibility = Visibility.Collapsed;
        PreviewLoading.Visibility = Visibility.Collapsed;
        PreviewErrorBox.Visibility = Visibility.Collapsed;
        PreviewVideoHost.Visibility = Visibility.Visible;
        UpdatePreviewMetaText();
        PreviewPlayIcon.Glyph = "\uE769";

        try
        {
            if (reuseHost)
            {
                // 播放器与 HWND 都还在（画面正渲染在悬浮窗里）：只停旧媒体，不重建
                _previewMpv!.SetVisible(true);
                _previewCoreReady = true;
            }
            else
            {
                _previewMpv = new MpvHost();
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
                _previewMpv.Attach(hwnd, PreviewVideoHost);
                _previewMpv.SetVisible(_previewTabVisible);
                await AppServices.Core.CallAsync("player.create", new JsonObject
                {
                    ["hwnd"] = _previewMpv.Hwnd.ToInt64(),
                });
                _previewCoreReady = true;
            }
            if (gen != _previewGeneration)
            {
                StopPreview(resetUi: true);
                return;
            }
            var headers = new JsonObject();
            foreach (var pair in info.Headers)
            {
                headers[pair.Key] = pair.Value;
            }
            await AppServices.Core.CallAsync("player.load", new JsonObject
            {
                ["url"] = info.Url,
                ["title"] = _film.Title,
                ["headers"] = headers,
                ["start"] = start,
            });
            if (gen != _previewGeneration)
            {
                StopPreview(resetUi: true);
                return;
            }
            _previewActive = true;
            _previewPaused = false;
            PreviewSeekSlider.IsEnabled = true;
            PreviewSeekSlider.Maximum = Math.Max(1, _previewDuration);
            PreviewCurTime.Text = FormatPreviewTime(_previewPosition);
            PreviewDurTime.Text = FormatPreviewTime(_previewDuration);
            PreviewPlayIcon.Glyph = "\uE769";
            StartPreviewTimer();
            _ = SavePreviewHistoryAsync(force: true);
        }
        catch (Exception ex)
        {
            if (gen == _previewGeneration)
            {
                StopPreview(resetUi: true);
                ShowPreviewError("播放器启动失败：" + ex.Message);
            }
        }
        finally
        {
            if (gen == _previewGeneration)
            {
                _previewResolving = false;
                PreviewLoadingRing.IsActive = false;
                PreviewLoading.Visibility = Visibility.Collapsed;
                UpdatePlaybackButtonsAvailability();
            }
        }
    }

    private void UpdatePreviewMetaText()
    {
        var source = string.IsNullOrWhiteSpace(_film.SourceName) ? "订阅源" : _film.SourceName;
        if (_film.PlayLines.Count > 0)
        {
            var lineIdx = Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1);
            var line = _film.PlayLines[lineIdx];
            var epIdx = Math.Clamp(Math.Max(0, _episode - 1), 0, Math.Max(0, line.Episodes.Count - 1));
            var ep = line.Episodes.Count > 0
                ? EpisodeDisplayName(line.Episodes[epIdx].Name, epIdx + 1, line.Episodes.Count)
                : "";
            PreviewMeta.Text = string.IsNullOrWhiteSpace(ep)
                ? $"{source} · {line.Name}"
                : $"{source} · {ep}";
        }
        else
        {
            PreviewMeta.Text = $"{source} · {_film.Title}";
        }
    }

    /// <summary>自动连播/悬浮窗切集后，把右侧选集高亮、集数文案和底部按钮同步到当前集。</summary>
    private void SyncEpisodeSelectionUi()
    {
        if (!_pageAlive)
        {
            return;
        }
        BuildEpisodes();
        DetailPlayText.Text = _film.Episodes > 0 ? $"悬浮窗播放 · 第 {_episode} 集" : "悬浮窗播放";
    }

    private async Task<double> ResolvePreviewStartAsync(int lineIdx, int epIdx)
    {
        if (!AppPrefs.Current.ResumePlayback)
        {
            return 0;
        }
        try
        {
            var entry = await PlaybackStore.FindAsync(_film.RealSiteKey ?? "", _film.RealItemId ?? "");
            if (entry is null || entry.Position < 5)
            {
                return 0;
            }
            if (entry.LineIndex != lineIdx || entry.EpisodeIndex != epIdx)
            {
                return 0;
            }
            if (entry.Duration > 0 && entry.Position > entry.Duration - 30)
            {
                return 0;
            }
            return entry.Position;
        }
        catch
        {
            return 0;
        }
    }

    private async Task SavePreviewHistoryAsync(bool force)
    {
        if (_film is null || !_film.IsReal || _previewPosition <= 1 || _previewDuration <= 0)
        {
            return;
        }
        if (!force && DateTime.UtcNow - _previewLastHistory < PlaybackStore.SaveInterval)
        {
            return;
        }
        _previewLastHistory = DateTime.UtcNow;
        try
        {
            var lineIdx = Math.Clamp(_lineIndex, 0, Math.Max(0, _film.PlayLines.Count - 1));
            var epIdx = Math.Max(0, _episode - 1);
            var name = _film.PlayLines.Count > 0 && lineIdx < _film.PlayLines.Count &&
                       _film.PlayLines[lineIdx].Episodes.Count > 0
                ? _film.PlayLines[lineIdx].Episodes[Math.Min(epIdx, _film.PlayLines[lineIdx].Episodes.Count - 1)].Name
                : _film.Episodes > 0 ? $"第 {_episode} 集" : "正片";
            await PlaybackStore.SaveAsync(
                _film.RealSiteKey ?? "",
                _film.RealItemId ?? "",
                _film.Title,
                _film.RemotePosterUrl,
                lineIdx,
                epIdx,
                name,
                _previewPosition,
                _previewDuration);
        }
        catch
        {
        }
    }

    private async void PreviewPlayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_previewResolving || _detailLoading || _film.PlayLines.Count == 0)
        {
            return;
        }
        _previewHasError = false;
        if (_previewActive && _previewCoreReady)
        {
            _previewEof = false;
            if (_previewDuration > 0 && _previewPosition >= _previewDuration - 0.8)
            {
                try
                {
                    await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = 0 });
                }
                catch
                {
                }
                _previewPosition = 0;
            }
            await SetPreviewPausedAsync(!_previewPaused);
            return;
        }
        await StartPreviewAsync();
    }

    private async Task SetPreviewPausedAsync(bool paused)
    {
        if (!_previewCoreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.pause", new JsonObject { ["paused"] = paused });
            _previewPaused = paused;
            _previewEof = false;
            PreviewPlayIcon.Glyph = paused ? "\uE768" : "\uE769";
        }
        catch
        {
        }
    }

    private async void PreviewSeek_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_previewSuppressSeek || !_previewActive || !_previewCoreReady)
        {
            return;
        }
        _previewPosition = e.NewValue;
        PreviewCurTime.Text = FormatPreviewTime(_previewPosition);
        try
        {
            await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = _previewPosition });
        }
        catch
        {
        }
    }

    private async void PreviewTimer_Tick(object? sender, object e)
    {
        if (!_previewActive || !_previewCoreReady || _previewTickBusy)
        {
            return;
        }
        _previewTickBusy = true;
        try
        {
            PlayerStateDto state;
            try
            {
                state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            }
            catch
            {
                return;
            }
            if (!_previewActive || !_previewCoreReady)
            {
                return;
            }
            if (state.Duration is > 0)
            {
                _previewDuration = state.Duration.Value;
            }
            if (state.TimePos is >= 0)
            {
                _previewPosition = state.TimePos.Value;
            }
            _previewPaused = state.Paused;
            _previewEof = state.Eof;
            if (_previewEof)
            {
                if (!_previewAutoNextPending)
                {
                    _ = HandlePreviewEofAsync();
                }
            }
            else
            {
                _previewEofNotified = false;
            }
            _previewSuppressSeek = true;
            PreviewSeekSlider.Maximum = Math.Max(1, _previewDuration);
            PreviewSeekSlider.Value = Math.Clamp(_previewPosition, 0, Math.Max(1, _previewDuration));
            PreviewCurTime.Text = FormatPreviewTime(_previewPosition);
            PreviewDurTime.Text = FormatPreviewTime(_previewDuration);
            _previewSuppressSeek = false;
            PreviewPlayIcon.Glyph = _previewPaused ? "\uE768" : "\uE769";
            if (!_previewPaused && _previewDuration > 0)
            {
                await SavePreviewHistoryAsync(force: false);
            }
        }
        finally
        {
            _previewTickBusy = false;
        }
    }

    private bool HasNextPreviewEpisode()
    {
        if (_film.PlayLines.Count == 0)
        {
            return _film.Episodes > _episode;
        }
        var lineIdx = Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1);
        var line = _film.PlayLines[lineIdx];
        if (line.Episodes.Count > 0 && _episode < line.Episodes.Count)
        {
            return true;
        }
        for (var i = lineIdx + 1; i < _film.PlayLines.Count; i++)
        {
            if (_film.PlayLines[i].Episodes.Count > 0)
            {
                return true;
            }
        }
        return _film.Episodes > _episode;
    }

    private bool AdvancePreviewEpisode()
    {
        if (_film.PlayLines.Count == 0)
        {
            if (_film.Episodes <= _episode) return false;
            _episode++;
            _film.CurrentEpisode = _episode;
            return true;
        }
        var lineIdx = Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1);
        var line = _film.PlayLines[lineIdx];
        if (line.Episodes.Count > 0 && _episode < line.Episodes.Count)
        {
            _episode++;
            _film.CurrentEpisode = _episode;
            return true;
        }
        for (var i = lineIdx + 1; i < _film.PlayLines.Count; i++)
        {
            if (_film.PlayLines[i].Episodes.Count == 0) continue;
            _lineIndex = i;
            _episode = 1;
            _film.CurrentEpisode = 1;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 小窗 EOF：默认 3 秒倒计时后自动下一集；用户暂停、换集、换片等操作会打断。
    /// 全屏 PlayerPage 有独立连播逻辑，这里只负责详情页内嵌小窗。
    /// </summary>
    private async Task HandlePreviewEofAsync()
    {
        if (_previewAutoNextPending || !_previewEof || !AppPrefs.Current.AutoNext)
        {
            return;
        }
        _previewAutoNextPending = true;
        var generation = _previewGeneration;
        try
        {
            if (!HasNextPreviewEpisode())
            {
                if (!_previewEofNotified)
                {
                    _previewEofNotified = true;
                    App.MainWindow?.ShowStatus("已是最后一集");
                }
                return;
            }
            for (var left = 3; left > 0; left--)
            {
                App.MainWindow?.ShowStatus($"{left} 秒后自动播放下一集…");
                await Task.Delay(1000);
                if (generation != _previewGeneration || !_previewEof)
                {
                    return;
                }
            }
            _previewEof = false;
            // 先按旧集保存片尾进度，再推进到下一集。
            await SavePreviewHistoryAsync(force: true);
            if (!AdvancePreviewEpisode())
            {
                return;
            }
            SyncEpisodeSelectionUi();
            await StartPreviewAsync();
        }
        finally
        {
            _previewAutoNextPending = false;
        }
    }

    private async void PreviewFullButton_Click(object sender, RoutedEventArgs e)
    {
        var active = _previewActive && _previewCoreReady && _previewInfo?.Url is { Length: > 0 };
        if (active)
        {
            await SavePreviewHistoryAsync(force: true);
        }
        var lineIdx = _film.PlayLines.Count > 0
            ? Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1)
            : 0;
        var epIdx = Math.Max(0, _episode - 1);
        var epName = _film.Episodes > 0 ? $"第 {_episode} 集" : "正片";
        if (_film.PlayLines.Count > 0 && lineIdx < _film.PlayLines.Count &&
            _film.PlayLines[lineIdx].Episodes.Count > 0)
        {
            epIdx = Math.Min(epIdx, _film.PlayLines[lineIdx].Episodes.Count - 1);
            epName = _film.PlayLines[lineIdx].Episodes[epIdx].Name;
        }
        var request = new PlayerRequest
        {
            Film = _film,
            Episode = _episode,
            EpisodeName = epName,
            SourceName = _film.SourceName,
            LineIndex = lineIdx,
            EpisodeIndex = epIdx,
            Info = active ? _previewInfo : null,
            StartPosition = active ? _previewPosition : 0,
        };
        AppServices.PendingFullScreenHandoff = TakePreviewHandoff(request);
        App.MainWindow?.OpenPlayer(request);
    }

    /// <summary>
    /// 把小窗正在播的 MpvHost + mpv 会话移交给全屏页（所有权转出，详情页不再引用它）。
    /// <para>2027-01-02：进全屏不再 player.create/load 重建，也不再留下小窗宿主窗口盖在全屏画面上。
    /// 线路 / 集与小窗当前不一致时不交接（全屏页按 request 自己起播），但会停掉小窗避免两边抢声。</para>
    /// </summary>
    public DetailPreviewHandoff? TakePreviewHandoff(PlayerRequest request)
    {
        var clampedLine = _film.PlayLines.Count > 0
            ? Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1) : 0;
        var clampedEp = Math.Max(0, _episode - 1);
        if (_film.PlayLines.Count > 0 && _film.PlayLines[clampedLine].Episodes.Count > 0)
        {
            clampedEp = Math.Clamp(clampedEp, 0, _film.PlayLines[clampedLine].Episodes.Count - 1);
        }
        var matches = _previewMpv is not null && _previewActive && _previewCoreReady
                      && _previewInfo?.Url is { Length: > 0 }
                      && clampedLine == request.LineIndex
                      && clampedEp == request.EpisodeIndex;
        if (!matches)
        {
            if (_previewActive || _previewMpv is not null)
            {
                try { StopPreview(resetUi: false); } catch { }
            }
            return null;
        }

        var handoff = new DetailPreviewHandoff
        {
            Request = request,
            Mpv = _previewMpv!,
            Info = _previewInfo,
            Paused = _previewPaused,
            Eof = _previewEof,
            Position = _previewPosition,
            Duration = _previewDuration,
        };
        _previewHandedOff = true;
        _previewTimer?.Stop();
        _previewGeneration++;
        _previewMpv = null;
        _previewActive = false;
        _previewCoreReady = false;
        _previewResolving = false;
        _previewPaused = true;
        ResetPreviewVisual();
        return handoff;
    }

    private async void FloatingPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_detailLoading || _film.PlayLines.Count == 0)
        {
            return;
        }
        if (!_film.IsReal)
        {
            Play_Click(sender, e);
            return;
        }
        if (_previewFloating)
        {
            _floatingPlayerWindow?.Activate();
            return;
        }
        if (!_previewActive || !_previewCoreReady)
        {
            await StartPreviewAsync();
        }
        if (_previewActive && _previewCoreReady && _previewMpv is not null)
        {
            await OpenFloatingPlayerAsync();
        }
    }

    private async Task OpenFloatingPlayerAsync()
    {
        if (_previewFloating || _previewMpv is null)
        {
            return;
        }
        var aspect = 16.0 / 9.0;
        try
        {
            var state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            if (state.Width > 0 && state.Height > 0)
            {
                aspect = (double)state.Width / state.Height;
            }
        }
        catch
        {
        }
        var mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
        try
        {
            _previewFloating = true;
            var binding = new FloatingPlayerBinding
            {
                EpisodeState = GetFloatingEpisodeState,
                PlayEpisode = SwitchFloatingEpisodeAsync,
            };
            _floatingPlayerWindow = new FloatingPlayerWindow(
                _previewMpv,
                mainHwnd,
                aspect,
                _film.Title,
                OnFloatingWindowClosed,
                binding);
            _floatingPlayerWindow.ShowFloating(mainHwnd);
            FloatingPlayback.Attach(_floatingPlayerWindow, _previewMpv);
        }
        catch (Exception ex)
        {
            _previewFloating = false;
            _floatingPlayerWindow = null;
            ShowPreviewError("悬浮窗播放失败：" + ex.Message);
        }
    }

    /// <summary>悬浮窗的集状态快照：当前线路的全部集名 + 当前集下标。</summary>
    private FloatingEpisodeState GetFloatingEpisodeState()
    {
        if (_film.PlayLines.Count > 0)
        {
            var lineIdx = Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1);
            var line = _film.PlayLines[lineIdx];
            var count = line.Episodes.Count > 0 ? line.Episodes.Count : 1;
            var names = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                names.Add(line.Episodes.Count > 0
                    ? EpisodeDisplayName(line.Episodes[i].Name, i + 1, count)
                    : "正片");
            }
            var idx = Math.Clamp(_episode - 1, 0, count - 1);
            return new FloatingEpisodeState(idx, count, names);
        }
        var total = Math.Max(1, _film.Episodes);
        var fallback = new List<string>(total);
        for (var i = 0; i < total; i++)
        {
            fallback.Add(_film.Episodes > 0 ? $"第 {i + 1} 集" : "正片");
        }
        return new FloatingEpisodeState(Math.Clamp(_episode - 1, 0, total - 1), total, fallback);
    }

    /// <summary>
    /// 悬浮窗内上一集/下一集/选集：复用同一个 mpv 实例与 HWND 只换媒体。
    /// 先解析新地址再停旧流（解析失败时旧集继续播，不黑屏）；脱离详情页后也照常工作。
    /// </summary>
    private async Task SwitchFloatingEpisodeAsync(int index)
    {
        if (_floatingSwitchBusy)
        {
            return;
        }
        if (!_previewFloating && !FloatingPlayback.IsActive)
        {
            return;
        }
        var lineIdx = _film.PlayLines.Count > 0
            ? Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1)
            : 0;
        var line = _film.PlayLines.Count > 0 ? _film.PlayLines[lineIdx] : null;
        var total = line is not null && line.Episodes.Count > 0 ? line.Episodes.Count : Math.Max(1, _film.Episodes);
        if (index < 0 || index >= total)
        {
            return;
        }
        var currentIdx = Math.Clamp(_episode - 1, 0, total - 1);
        if (index == currentIdx)
        {
            return;
        }
        _floatingSwitchBusy = true;
        var attached = _pageAlive && _previewFloating && _previewMpv is not null && !FloatingPlayback.Detached;
        var gen = ++_previewGeneration;
        _previewAutoNextPending = false;
        try
        {
            App.MainWindow?.ShowStatus($"正在切换第 {index + 1} 集…");
            PlayInfoDto? info = null;
            try
            {
                info = await RealCatalogService.ResolvePlayAsync(_film, lineIdx, index);
            }
            catch (Exception ex)
            {
                info = new PlayInfoDto { Title = _film.Title, Note = ex.Message };
            }
            if (gen != _previewGeneration || !(_previewFloating || FloatingPlayback.IsActive))
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(info?.Url))
            {
                App.MainWindow?.ShowStatus("切换失败：" + (info?.Note ?? "片源没有返回可播放的地址"));
                return;
            }
            var start = await ResolvePreviewStartAsync(lineIdx, index);
            if (gen != _previewGeneration || !(_previewFloating || FloatingPlayback.IsActive))
            {
                return;
            }
            // 换集前先抓一次实时进度并落盘（脱离详情页后页面定时器已停，字段是旧值）。
            try
            {
                var st = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
                if (st.TimePos is >= 0)
                {
                    _previewPosition = st.TimePos.Value;
                }
                if (st.Duration is > 0)
                {
                    _previewDuration = st.Duration.Value;
                }
            }
            catch
            {
            }
            await SavePreviewHistoryAsync(force: true);
            var headers = new JsonObject();
            foreach (var pair in info.Headers)
            {
                headers[pair.Key] = pair.Value;
            }
            try
            {
                AppServices.Core.Call("player.stop");
            }
            catch
            {
            }
            try
            {
                await AppServices.Core.CallAsync("player.load", new JsonObject
                {
                    ["url"] = info.Url,
                    ["title"] = _film.Title,
                    ["headers"] = headers,
                    ["start"] = start,
                });
            }
            catch (Exception ex)
            {
                _previewActive = false;
                _previewCoreReady = false;
                _previewPaused = true;
                App.MainWindow?.ShowStatus("切换失败：" + ex.Message);
                return;
            }
            if (gen != _previewGeneration)
            {
                return;
            }
            _episode = index + 1;
            _film.CurrentEpisode = _episode;
            _previewKey = $"{lineIdx}|{index}";
            _previewInfo = info;
            _previewPosition = start;
            _previewDuration = 0;
            _previewPaused = false;
            _previewEof = false;
            _previewHasError = false;
            _previewResolving = false;
            _previewCoreReady = true;
            _previewActive = true;
            if (attached && _pageAlive)
            {
                PreviewVideoHost.Visibility = Visibility.Visible;
                BackdropImage.Visibility = Visibility.Collapsed;
                PreviewScrim.Visibility = Visibility.Collapsed;
                PosterChip.Visibility = Visibility.Collapsed;
                PreviewBigPlay.Visibility = Visibility.Collapsed;
                PreviewLoading.Visibility = Visibility.Collapsed;
                PreviewLoadingRing.IsActive = false;
                PreviewErrorBox.Visibility = Visibility.Collapsed;
                PreviewSeekSlider.IsEnabled = true;
                PreviewSeekSlider.Maximum = Math.Max(1, _previewDuration);
                PreviewSeekSlider.Value = 0;
                PreviewCurTime.Text = FormatPreviewTime(start);
                PreviewDurTime.Text = "00:00";
                PreviewPlayIcon.Glyph = "\uE769";
                UpdatePreviewMetaText();
                SyncEpisodeSelectionUi();
                StartPreviewTimer();
            }
            _ = SavePreviewHistoryAsync(force: true);
            App.MainWindow?.ShowStatus($"第 {_episode} 集");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("切换失败：" + ex.Message);
        }
        finally
        {
            _floatingSwitchBusy = false;
        }
    }

    private void ReturnPreviewFromFloating()
    {
        if (!_previewFloating)
        {
            return;
        }
        _previewFloating = false;
        _floatingPlayerWindow = null;
        try
        {
            var mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            _previewMpv?.Reparent(mainHwnd, PreviewVideoHost);
            _previewMpv?.SetVisible(_previewTabVisible);
        }
        catch
        {
        }
    }

    /// <summary>
    /// 悬浮窗被用户关闭时的回调。
    ///
    /// <p>页面还在 → 照旧把画面接回详情页小窗；页面已离开（切了 tab）→ 播放归
    /// <see cref="FloatingPlayback"/> 所有，直接整体关停，绝不再往页面控件上挂。</p>
    /// </summary>
    private void OnFloatingWindowClosed()
    {
        if (_pageAlive && !FloatingPlayback.Detached)
        {
            ReturnPreviewFromFloating();
            return;
        }
        FloatingPlayback.Shutdown();
    }

    /// <summary>小窗滚出视口时隐藏置顶 mpv HWND，避免它悬在页面其他内容上；音频继续。</summary>
    private void PageScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // 悬浮播放时宿主挂在悬浮窗上，这里一次 SetVisible(false) 就会让悬浮窗变黑
        if (_previewMpv is null || !_previewActive || _previewFloating || FloatingPlayback.IsActive)
        {
            return;
        }
        try
        {
            var top = PreviewStage.TransformToVisual(PageScroll).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            var bottom = top + PreviewStage.ActualHeight;
            var fullyVisible = top >= -0.5 && bottom <= PageScroll.ActualHeight + 0.5;
            _previewMpv.SetVisible(_previewTabVisible && fullyVisible);
        }
        catch
        {
            // 布局过渡帧忽略
        }
    }

    /// <summary>
    /// 播放 Tab 被侧栏切走时只隐藏 mpv HWND，不停止/不销毁播放会话；
    /// 回到播放 Tab 时再显示并重算区域。
    /// </summary>
    public void SetPlaybackTabVisible(bool visible)
    {
        _previewTabVisible = visible;
        // 悬浮窗正在播时，mpv 宿主已经挂到悬浮窗上：这里一 Hide 就会让悬浮窗变黑。
        // （以前切到首页/直播/搜索时正是被这一步隐藏的，表现为「切 tab 黑屏」。）
        if (_previewFloating || FloatingPlayback.IsActive)
        {
            return;
        }
        if (_previewMpv is null || !_previewActive)
        {
            return;
        }
        try
        {
            if (visible)
            {
                _previewMpv.Rebind(PreviewVideoHost);
            }
            _previewMpv.SetVisible(visible);
        }
        catch
        {
        }
    }

    private static string FormatPreviewTime(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }
}
