using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Pages;

public sealed partial class DetailPage
{
    private Film _crossOriginFilm = new();
    private readonly HashSet<string> _crossExcludedSites = new(StringComparer.Ordinal);
    private readonly HashSet<string> _crossFailedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Film> _crossRaw = new(StringComparer.Ordinal);
    private readonly List<CrossSourceCandidate> _crossCandidates = new();
    private CancellationTokenSource? _crossCts;
    private int _crossGeneration;
    private bool _crossAliasTried;
    private bool _crossAutoTried;
    private bool _crossHandling;
    private bool _crossSearching;
    private bool _crossSearchAuto;
    private bool _crossAutoPicked;
    private bool _crossLeaving;
    private bool _crossPendingStart;
    private string? _crossValidatingKey;
    private string _crossMessage = "";
    private int _crossTotalSites;
    private int _crossDoneSites;
    private string _favoriteSourceId = "";
    private string _favoriteItemId = "";

    private static string CrossKey(Film film) => $"{film.RealSiteKey}#{film.RealItemId}";

    private static bool SameCrossFilm(Film a, Film b) =>
        string.Equals(a.RealSiteKey, b.RealSiteKey, StringComparison.Ordinal) &&
        string.Equals(a.RealItemId, b.RealItemId, StringComparison.Ordinal);

    private void ResetCrossSourceForNavigation(Film film)
    {
        CancelCrossSourceSearch(closeOverlay: true);
        _crossLeaving = false;
        _crossOriginFilm = film;
        _crossExcludedSites.Clear();
        if (!string.IsNullOrWhiteSpace(film.RealSiteKey)) _crossExcludedSites.Add(film.RealSiteKey);
        _crossAliasTried = false;
        _crossAutoTried = false;
        _crossHandling = false;
        _crossPendingStart = !string.IsNullOrWhiteSpace(AppServices.PendingCrossSourceRequest);
        AppServices.PendingCrossSourceRequest = null;
    }

    private void StartPendingCrossSourceIfNeeded()
    {
        if (!_crossPendingStart) return;
        _crossPendingStart = false;
        _ = BeginCrossSourceSearchAsync(auto: false);
    }

    private void CancelCrossSourceSearch(bool closeOverlay)
    {
        _crossGeneration++;
        _crossSearching = false;
        _crossValidatingKey = null;
        try { _crossCts?.Cancel(); } catch { }
        _crossCts?.Dispose();
        _crossCts = null;
        if (closeOverlay)
        {
            _crossMessage = "";
            CrossSourceOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void RunOnCrossUi(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(() => action());
    }

    private void AddCrossRawFilm(Film film, int generation)
    {
        if (generation != _crossGeneration || _crossLeaving) return;
        _crossRaw[film.Id] = film;
        RebuildCrossCandidates();
    }

    private void RebuildCrossCandidates()
    {
        _crossCandidates.Clear();
        _crossCandidates.AddRange(
            CrossSourceRules.Rank(_crossOriginFilm.Title, _crossOriginFilm.Year, _crossRaw.Values)
                .Take(40));
        RenderCrossSourceOverlay();
    }

    private async Task<Film?> ValidateCrossCandidateAsync(Film candidate, int timeoutMs = 6000)
    {
        try
        {
            var task = RealCatalogService.LoadDetailAsync(candidate);
            var finished = await Task.WhenAny(task, Task.Delay(Math.Max(500, timeoutMs)));
            if (finished != task)
            {
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return null;
            }
            await task;
            return candidate.PlayLines.Count > 0 ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task HandleCrossSourceDetailUnavailableAsync()
    {
        if (_crossHandling || _crossLeaving || !_film.IsReal) return;
        _crossHandling = true;
        try
        {
            var failed = _film;
            var canonical = SameCrossFilm(failed, _crossOriginFilm);
            if (!string.IsNullOrWhiteSpace(failed.RealSiteKey)) _crossExcludedSites.Add(failed.RealSiteKey);
            if (canonical && !_crossAliasTried)
            {
                _crossAliasTried = true;
                var alias = CrossSourceAliasStore.Find(
                    _crossOriginFilm.RealSiteKey ?? "", _crossOriginFilm.RealItemId ?? "");
                if (alias is not null)
                {
                    var target = alias.ToFilm();
                    var validated = await ValidateCrossCandidateAsync(target);
                    if (!_crossLeaving && validated is not null)
                    {
                        await ApplyCrossCandidateAsync(
                            new CrossSourceCandidate { Film = validated, Exact = true, Score = 100 },
                            fromAlias: true);
                        return;
                    }
                    CrossSourceAliasStore.Remove(
                        _crossOriginFilm.RealSiteKey ?? "", _crossOriginFilm.RealItemId ?? "");
                }
            }
            else if (!canonical)
            {
                _crossAliasTried = true;
                CrossSourceAliasStore.Remove(
                    _crossOriginFilm.RealSiteKey ?? "", _crossOriginFilm.RealItemId ?? "");
            }
            if (!_crossAutoTried && AppPrefs.Current.AutoCrossSourceRecover && !_crossLeaving)
            {
                _crossAutoTried = true;
                await BeginCrossSourceSearchAsync(auto: true);
            }
        }
        finally
        {
            _crossHandling = false;
        }
    }

    private async Task<bool> ApplyHistorySelectionAsync(Film target)
    {
        var history = await PlaybackStore.FindAsync(target.RealSiteKey ?? "", target.RealItemId ?? "");
        if (history is null || target.PlayLines.Count == 0) return false;
        _lineIndex = Math.Clamp(history.LineIndex, 0, target.PlayLines.Count - 1);
        var eps = target.PlayLines[_lineIndex].Episodes.Count;
        _episode = Math.Clamp(history.EpisodeIndex + 1, 1, Math.Max(1, eps));
        target.CurrentEpisode = _episode;
        return true;
    }

    private async Task<string?> FindOldLineNameAsync(HistoryItemDto history)
    {
        Film? owner = SameCrossFilm(_film, new Film { RealSiteKey = history.SourceId, RealItemId = history.ItemId })
            ? _film
            : SameCrossFilm(_crossOriginFilm, new Film { RealSiteKey = history.SourceId, RealItemId = history.ItemId })
                ? _crossOriginFilm
                : CatalogStore.Get($"tvbox:{history.SourceId}:{history.ItemId}");
        if (owner is null || owner.PlayLines.Count == 0) return null;
        if (history.LineIndex < 0 || history.LineIndex >= owner.PlayLines.Count) return null;
        return owner.PlayLines[history.LineIndex].Name;
    }

    private async Task ApplyCrossCandidateAsync(CrossSourceCandidate candidate, bool fromAlias = false)
    {
        var target = candidate.Film;
        if (!target.IsReal) return;
        var origin = _crossOriginFilm;
        var mapped = new CrossSourcePlayback { LineIndex = 0, EpisodeIndex = 0, LineName = "", EpisodeName = "" };
        HistoryItemDto? oldHistory = null;
        if (!fromAlias)
        {
            oldHistory = await PlaybackStore.FindAsync(_film.RealSiteKey ?? "", _film.RealItemId ?? "");
            oldHistory ??= await PlaybackStore.FindAsync(origin.RealSiteKey ?? "", origin.RealItemId ?? "");
            var oldLineName = oldHistory is null ? null : await FindOldLineNameAsync(oldHistory);
            var picked = CrossSourceRules.PickPlayback(
                target.PlayLines, oldLineName, oldHistory?.EpisodeName, oldHistory?.Position ?? 0);
            if (picked is not null) mapped = picked;
            CrossSourceAliasStore.Save(origin.RealSiteKey ?? "", origin.RealItemId ?? "", target);
            if (oldHistory is not null && target.PlayLines.Count > 0)
            {
                await PlaybackStore.SaveAsync(
                    target.RealSiteKey ?? "",
                    target.RealItemId ?? "",
                    target.Title,
                    target.RemotePosterUrl ?? oldHistory.Cover,
                    mapped.LineIndex,
                    mapped.EpisodeIndex,
                    mapped.EpisodeName,
                    oldHistory.Position,
                    oldHistory.Duration);
                if (!string.Equals(oldHistory.SourceId, target.RealSiteKey, StringComparison.Ordinal) ||
                    !string.Equals(oldHistory.ItemId, target.RealItemId, StringComparison.Ordinal))
                {
                    await PlaybackStore.RemoveAsync(oldHistory.SourceId, oldHistory.ItemId);
                }
            }
        }
        if (_crossLeaving) return;
        var hadHistory = oldHistory is not null && target.PlayLines.Count > 0;
        if (fromAlias || !hadHistory)
        {
            await ApplyHistorySelectionAsync(target);
        }
        else
        {
            _lineIndex = Math.Clamp(mapped.LineIndex, 0, Math.Max(0, target.PlayLines.Count - 1));
            _episode = mapped.EpisodeIndex + 1;
            target.CurrentEpisode = _episode;
        }
        CancelCrossSourceSearch(closeOverlay: true);
        _crossMessage = "";
        _crossRaw.Clear();
        _crossCandidates.Clear();
        ResetPreviewOnNavigate();
        _detailLoading = false;
        _film = target;
        ShowFilm();
        _ = SyncFavoriteAsync();
        App.MainWindow?.ShowStatus(
            hadHistory
                ? $"已切到 {target.SourceName} · {mapped.EpisodeName} · 进度已接续"
                : $"已切到 {target.SourceName}");
    }

    private async Task ValidateAndAdoptAsync(CrossSourceCandidate candidate)
    {
        if (_crossValidatingKey is not null) return;
        var generation = _crossGeneration;
        var key = CrossKey(candidate.Film);
        _crossValidatingKey = key;
        _crossMessage = "";
        RenderCrossSourceOverlay();
        var validated = await ValidateCrossCandidateAsync(candidate.Film);
        if (generation != _crossGeneration || _crossLeaving) return;
        if (validated is null)
        {
            _crossFailedKeys.Add(key);
            _crossValidatingKey = null;
            _crossMessage = $"「{candidate.Film.Title}」未验证出可播线路，请换一个候选或重试";
            RenderCrossSourceOverlay();
            return;
        }
        _crossValidatingKey = null;
        await ApplyCrossCandidateAsync(candidate);
    }

    private void CrossSourceCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CrossSourceCandidate candidate })
        {
            _ = ValidateAndAdoptAsync(candidate);
        }
    }

    private void CrossSourceClose_Click(object sender, RoutedEventArgs e)
    {
        CancelCrossSourceSearch(closeOverlay: true);
    }

    private void CrossSourceRetry_Click(object sender, RoutedEventArgs e) =>
        _ = BeginCrossSourceSearchAsync(auto: false);

    private void DetailRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_detailLoading) return;
        _detailLoading = true;
        _film.PlayNote = null;
        ShowFilm();
        _ = LoadRealDetailAsync();
    }

    private void CrossSource_Click(object sender, RoutedEventArgs e)
    {
        if (!_film.IsReal)
        {
            App.MainWindow?.ShowStatus("当前条目没有可搜索的跨源信息");
            return;
        }
        _ = BeginCrossSourceSearchAsync(auto: false);
    }

    private async Task BeginCrossSourceSearchAsync(bool auto)
    {
        if (_crossLeaving) return;
        CancelCrossSourceSearch(closeOverlay: false);
        var generation = _crossGeneration;
        _crossSearching = true;
        _crossSearchAuto = auto;
        _crossAutoPicked = false;
        _crossValidatingKey = null;
        _crossMessage = "";
        _crossDoneSites = 0;
        _crossFailedKeys.Clear();
        _crossRaw.Clear();
        _crossCandidates.Clear();
        _crossTotalSites = 0;
        CrossSourceTitle.Text = $"跨源找回 · {_crossOriginFilm.Title}";
        CrossSourceOverlay.Visibility = Visibility.Visible;
        RenderCrossSourceOverlay();

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        _crossCts = cts;
        var startedAt = DateTime.UtcNow;
        bool Valid() => !_crossLeaving && generation == _crossGeneration;
        bool Current() => Valid() && !cts.IsCancellationRequested;
        var timedOut = false;
        try
        {
            var config = await TvBoxConfigService.LoadAsync();
            if (!Valid()) return;
            var targets = config.Sites
                .Where(s => s.Type == 3 && s.Searchable &&
                            !string.IsNullOrWhiteSpace(s.Key) &&
                            !_crossExcludedSites.Contains(s.Key))
                .ToList();
            _crossTotalSites = targets.Count;
            _crossDoneSites = 0;
            if (targets.Count == 0)
            {
                _crossSearching = false;
                _crossMessage = "当前订阅没有其他可用的可搜站点";
                RenderCrossSourceOverlay();
                return;
            }
            var targetKeys = targets.Select(x => x.Key).ToList();
            var originTitle = _crossOriginFilm.Title;
            var originYear = _crossOriginFilm.Year;
            RunOnCrossUi(RenderCrossSourceOverlay);

            foreach (var query in CrossSourceRules.TitleQueries(originTitle))
            {
                if (!Current() || _crossCandidates.Any(x => x.Exact)) break;
                _crossDoneSites = 0;
                RunOnCrossUi(RenderCrossSourceOverlay);
                Task searchTask;
                try
                {
                    searchTask = RealCatalogService.SearchAllAsync(
                        query,
                        film => RunOnCrossUi(() =>
                        {
                            if (Current()) AddCrossRawFilm(film, generation);
                        }),
                        cancellationToken: cts.Token,
                        onSiteReport: _ => RunOnCrossUi(() =>
                        {
                            if (!Current()) return;
                            _crossDoneSites++;
                            RenderCrossSourceOverlay();
                        }),
                        selectedSiteKeys: targetKeys);
                }
                catch (Exception ex)
                {
                    if (Current() && string.IsNullOrEmpty(_crossMessage))
                        _crossMessage = $"搜索失败：{ex.Message}";
                    continue;
                }
                var remaining = TimeSpan.FromSeconds(8) - (DateTime.UtcNow - startedAt);
                var finished = await Task.WhenAny(
                    searchTask,
                    Task.Delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1)));
                if (finished != searchTask)
                {
                    timedOut = true;
                    try { cts.Cancel(); } catch { }
                    _ = searchTask.ContinueWith(
                        t => _ = t.Exception,
                        TaskContinuationOptions.OnlyOnFaulted);
                    break;
                }
                try
                {
                    await searchTask;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    if (Valid() && string.IsNullOrEmpty(_crossMessage))
                        _crossMessage = $"搜索失败：{ex.Message}";
                }
            }
            if (!Valid()) return;
            _crossSearching = false;
            _crossValidatingKey = null;
            if (timedOut || cts.IsCancellationRequested)
            {
                _crossMessage = _crossCandidates.Count > 0
                    ? "搜索在 8 秒预算内未全部完成，可重试或手动选择已找到的候选"
                    : "搜索超时（8 秒），可以重试";
                RunOnCrossUi(RenderCrossSourceOverlay);
                return;
            }
            if (auto && !_crossAutoPicked)
            {
                _crossAutoPicked = true;
                var exact = _crossCandidates
                    .Where(x => x.Exact && !_crossFailedKeys.Contains(CrossKey(x.Film)))
                    .ToList();
                foreach (var candidate in exact)
                {
                    if (!Valid()) return;
                    var left = TimeSpan.FromSeconds(8) - (DateTime.UtcNow - startedAt);
                    if (left <= TimeSpan.Zero)
                    {
                        timedOut = true;
                        break;
                    }
                    var key = CrossKey(candidate.Film);
                    _crossValidatingKey = key;
                    _crossMessage = $"正在验证同名候选：{candidate.Film.SourceName}";
                    RunOnCrossUi(RenderCrossSourceOverlay);
                    var validated = await ValidateCrossCandidateAsync(
                        candidate.Film,
                        (int)Math.Clamp(left.TotalMilliseconds, 800, 6000));
                    if (!Valid()) return;
                    if (validated is not null)
                    {
                        _crossValidatingKey = null;
                        await ApplyCrossCandidateAsync(candidate);
                        return;
                    }
                    _crossFailedKeys.Add(key);
                }
                _crossValidatingKey = null;
                _crossMessage = timedOut
                    ? "搜索与自动验证已用完 8 秒预算，可以重试或手动选择已找到的候选"
                    : exact.Count > 0
                    ? "同名候选都未能验证出可播线路，可以手动选择或重试"
                    : _crossCandidates.Count > 0
                        ? "没有同名结果；相似影片已列在下面，请手动选择"
                        : "没有找到同名或相似影片";
                RunOnCrossUi(RenderCrossSourceOverlay);
            }
            else
            {
                if (_crossCandidates.Count == 0 && string.IsNullOrEmpty(_crossMessage))
                    _crossMessage = "没有找到同名或相似影片";
                RunOnCrossUi(RenderCrossSourceOverlay);
            }
        }
        catch (Exception ex)
        {
            if (Valid())
            {
                _crossSearching = false;
                _crossValidatingKey = null;
                _crossMessage = $"搜索失败：{ex.Message}";
                RunOnCrossUi(RenderCrossSourceOverlay);
            }
        }
    }

    private Border MakeCrossCandidateRow(CrossSourceCandidate candidate)
    {
        var key = CrossKey(candidate.Film);
        var failed = _crossFailedKeys.Contains(key);
        var validating = _crossValidatingKey == key;
        var enabled = _crossValidatingKey is null && !failed;
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var surface = (Brush)Application.Current.Resources["Surface2Brush"];
        var line = (Brush)Application.Current.Resources["LineBrush"];

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var texts = new StackPanel { Spacing = 3 };
        texts.Children.Add(new TextBlock
        {
            Text = candidate.Film.Title,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = failed ? muted : paper,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var meta = string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(candidate.Film.SourceName) ? candidate.Film.RealSiteKey : candidate.Film.SourceName,
            candidate.Film.Year > 0 ? candidate.Film.Year.ToString() : null,
            string.IsNullOrWhiteSpace(candidate.Film.Remarks) ? candidate.Film.Note : candidate.Film.Remarks,
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        texts.Children.Add(new TextBlock
        {
            Text = meta,
            FontSize = 10.5,
            Foreground = muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        grid.Children.Add(texts);
        var badge = new TextBlock
        {
            Text = failed ? "无可用线路" : validating ? "验证中…" : candidate.Exact ? "同名" : "相似",
            FontSize = 10.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = failed ? muted : candidate.Exact ? accent : muted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);

        var button = new Button
        {
            Content = grid,
            Tag = candidate,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(7),
            Background = surface,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            IsEnabled = enabled,
        };
        button.Click += CrossSourceCandidate_Click;
        return new Border { Child = button };
    }

    private void RenderCrossSourceOverlay()
    {
        if (_crossLeaving) return;
        if (_crossValidatingKey is not null)
        {
            CrossSourceStatus.Text = "正在验证候选详情，确认可播线路…";
            CrossSourceProgress.Visibility = Visibility.Visible;
        }
        else if (_crossSearching)
        {
            CrossSourceStatus.Text = _crossTotalSites > 0
                ? $"正在当前订阅的 {_crossTotalSites} 个可搜站点里查找 · 已完成 {_crossDoneSites}"
                : "正在搜索当前订阅的可搜站点…";
            CrossSourceProgress.Visibility = Visibility.Visible;
        }
        else
        {
            CrossSourceStatus.Text = _crossTotalSites > 0
                ? $"已搜索 {_crossTotalSites} 个站点 · 找到 {_crossCandidates.Count} 个候选"
                : "当前订阅没有其他可搜站点";
            CrossSourceProgress.Visibility = Visibility.Collapsed;
        }
        CrossSourceMessage.Text = _crossMessage;
        CrossSourceMessage.Visibility = string.IsNullOrWhiteSpace(_crossMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;
        CrossSourceRetryButton.IsEnabled = !_crossSearching && _crossValidatingKey is null;
        CrossSourceResults.Children.Clear();
        if (_crossCandidates.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = _crossSearching ? "正在聚合当前订阅里各站的搜索结果…" : "没有找到候选。可以重试，或确认片名年份后到搜索页手动查找。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 18, 0, 18),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            CrossSourceResults.Children.Add(hint);
            return;
        }
        var exact = _crossCandidates.Where(x => x.Exact).ToList();
        var similar = _crossCandidates.Where(x => !x.Exact).ToList();
        if (exact.Count > 0)
        {
            CrossSourceResults.Children.Add(new TextBlock
            {
                Text = "同名结果",
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Margin = new Thickness(2, 2, 0, 0),
            });
            foreach (var candidate in exact) CrossSourceResults.Children.Add(MakeCrossCandidateRow(candidate));
        }
        if (similar.Count > 0)
        {
            CrossSourceResults.Children.Add(new TextBlock
            {
                Text = "相似结果",
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(2, 8, 0, 0),
            });
            foreach (var candidate in similar) CrossSourceResults.Children.Add(MakeCrossCandidateRow(candidate));
        }
    }
}
