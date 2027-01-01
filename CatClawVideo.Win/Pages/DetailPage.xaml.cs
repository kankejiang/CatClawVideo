using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawVideo.Win.Pages;

public sealed partial class DetailPage : Page
{
    /// <summary>供常驻播放 Tab 判断“同一部片的详情已经打开”，避免重复导航打断播放。</summary>
    public string CurrentFilmId => _film?.Id ?? "";

    private static readonly Windows.UI.Color[] CastColors =
    {
        Windows.UI.Color.FromArgb(255, 183, 90, 67),
        Windows.UI.Color.FromArgb(255, 79, 122, 134),
        Windows.UI.Color.FromArgb(255, 123, 102, 77),
        Windows.UI.Color.FromArgb(255, 110, 91, 132),
        Windows.UI.Color.FromArgb(255, 68, 112, 90),
        Windows.UI.Color.FromArgb(255, 138, 93, 108),
    };

    private Film _film = new();
    private int _episode = 1;
    private bool _favorite;
    private int _lineIndex;
    private bool _detailLoading;
    private readonly List<EpisodeVm> _episodeItems = new();
    private const int EpisodePageSize = 8;
    private int _episodePage = 1;
    private double _splitHeight = double.NaN;

    public DetailPage()
    {
        InitializeComponent();
        PageScroll.SizeChanged += PageScroll_SizeChanged;
        Loaded += (_, _) => UpdateSplitLayout();
    }

    private void PageScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplitLayout();

    /// <summary>
    /// 播放小窗与右侧选集框共享同一高度：随页面可视高度伸缩；
    /// 宽度方面播放卡占满左列剩余空间、选集框固定 280，一起随窗口横向变化。
    /// 右侧列表区使用 * 行并在内部滚动，压矮时页码条不会被挤出面板。
    /// </summary>
    private void UpdateSplitLayout()
    {
        if (PageScroll is null || PreviewCard is null || EpisodePanel is null ||
            DetailHeaderRow is null || PreviewActions is null)
        {
            return;
        }
        var viewport = PageScroll.ActualHeight > 0 ? PageScroll.ActualHeight : PageScroll.ViewportHeight;
        if (viewport <= 0)
        {
            return;
        }
        var header = DetailHeaderRow.ActualHeight > 0
            ? DetailHeaderRow.ActualHeight + DetailHeaderRow.Margin.Top + DetailHeaderRow.Margin.Bottom
            : 70;
        // 左列 StackPanel Spacing=14；再给下一个分区留约 18 的露头，避免首屏被完全顶满。
        var actions = PreviewActions.ActualHeight > 0 ? PreviewActions.ActualHeight + 14 : 56;
        var target = Math.Clamp(viewport - header - actions - 18, 300, 560);
        if (!double.IsNaN(_splitHeight) && Math.Abs(_splitHeight - target) < 0.5)
        {
            return;
        }
        _splitHeight = target;
        PreviewCard.Height = target;
        EpisodePanel.Height = target;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // 页面可能从缓存回来；离开时置 false，回来后必须恢复，否则悬浮窗回调会走错分支
        _pageAlive = true;
        base.OnNavigatedTo(e);
        EnsurePreviewDoubleClickHook();
        var handoff = AppServices.PendingDetailPreview;
        AppServices.PendingDetailPreview = null;
        ResetPreviewOnNavigate();
        var requestedId = e.Parameter is string id ? id : null;
        _film = CatalogStore.Get(requestedId) ?? new Film
        {
            Id = "",
            Title = "影片不存在",
            En = "NOT FOUND",
            Description = "当前片库中没有这部影片，可能已被站点移除。",
            SourceName = "",
        };
        _episode = _film.CurrentEpisode;
        _lineIndex = 0;
        var adoptPreview = handoff is not null &&
                           string.Equals(handoff.Request.Film.Id, _film.Id, StringComparison.Ordinal);
        if (adoptPreview)
        {
            // 全屏里可能换了集/线路：优先用播放页交回的现场，详情页按同一集恢复。
            if (handoff!.Request.Episode > 0)
            {
                _episode = handoff.Request.Episode;
                _film.CurrentEpisode = _episode;
            }
            _lineIndex = Math.Clamp(handoff.Request.LineIndex, 0, Math.Max(0, _film.PlayLines.Count - 1));
        }
        else if (handoff is not null)
        {
            // 找不到对应影片时不能把 mpv 留在后台。
            AppServices.StopAllPlayback();
        }
        // 「继续播放」进来：先按历史记录对齐线路/选集（真实线路不匹配时在详情加载后再夹紧），随后自动起播内嵌小窗。
        var autoPlay = AppServices.PendingDetailAutoPlay;
        AppServices.PendingDetailAutoPlay = null;
        var autoPlayPreview = !adoptPreview && autoPlay is not null &&
                              string.Equals(autoPlay.FilmId, _film.Id, StringComparison.Ordinal);
        if (autoPlayPreview)
        {
            _episode = Math.Max(1, autoPlay!.EpisodeIndex + 1);
            _film.CurrentEpisode = _episode;
            _lineIndex = Math.Max(0, autoPlay.LineIndex);
        }
        ResetCrossSourceForNavigation(_film);
        _favoriteSourceId = _film.RealSiteKey ?? "";
        _favoriteItemId = _film.RealItemId ?? "";
        if (_film.IsReal)
        {
            _detailLoading = true;
            ShowFilm();
            if (adoptPreview)
            {
                AdoptPreviewHandoff(handoff!);
            }
            _ = LoadRealDetailAsync(autoPlayPreview);
            _ = SyncFavoriteAsync();
            StartPendingCrossSourceIfNeeded();
        }
        else
        {
            ShowFilm();
            if (adoptPreview)
            {
                AdoptPreviewHandoff(handoff!);
            }
        }
    }

    private async Task LoadRealDetailAsync(bool autoPlayPreview = false)
    {
        try
        {
            await RealCatalogService.LoadDetailAsync(_film);
        }
        catch (Exception ex)
        {
            _film.PlayNote = $"详情加载失败：{ex.Message}";
        }
        finally
        {
            _detailLoading = false;
            if (autoPlayPreview && _film.PlayLines.Count > 0)
            {
                // 线路/选集按历史记录对齐到真实线路结构上；进度由 StartPreviewAsync → ResolvePreviewStartAsync 从历史续上。
                _lineIndex = Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1);
                var line = _film.PlayLines[_lineIndex];
                if (line.Episodes.Count > 0)
                {
                    _episode = Math.Clamp(_episode, 1, line.Episodes.Count);
                    _film.CurrentEpisode = _episode;
                }
            }
            ShowFilm();
            if (string.IsNullOrWhiteSpace(_film.Cast) ||
                _film.CastCredits.Count == 0 ||
                string.IsNullOrWhiteSpace(_film.Director))
            {
                _ = EnrichCreditsAsync(_film);
            }
        }
        if (_film.IsReal && _film.PlayLines.Count == 0)
        {
            await HandleCrossSourceDetailUnavailableAsync();
        }
        if (autoPlayPreview && _film.PlayLines.Count > 0)
        {
            await StartPreviewAsync();
        }
    }

    /// <summary>订阅详情缺演职员时，用豆瓣公开接口异步补姓名/头像/角色；配置了 TMDB Key 时缺失字段回退 TMDB。</summary>
    private async Task EnrichCreditsAsync(Film film)
    {
        var credits = await DoubanCreditsService.LookupAsync(film.Title, film.Year);
        TmdbDetails? tmdb = null;
        if (TmdbService.CurrentKey.Length > 0 &&
            (credits is null || credits.Actors.Count == 0 || string.IsNullOrWhiteSpace(credits.Director)))
        {
            tmdb = await TmdbService.LookupAsync(film.Title, film.Year);
        }
        if (!ReferenceEquals(_film, film)) return;
        var changed = false;
        if (tmdb is not null)
        {
            if (tmdb.Actors.Count > 0 && (credits is null || credits.Actors.Count == 0))
            {
                _film.CastCredits = tmdb.Actors.ToList();
                _film.Cast = string.Join(" / ", tmdb.Actors.Select(a => a.Name));
            }
            if (string.IsNullOrWhiteSpace(_film.Director) && !string.IsNullOrWhiteSpace(tmdb.Director))
            {
                _film.Director = tmdb.Director;
            }
            if (string.IsNullOrWhiteSpace(_film.Description) && !string.IsNullOrWhiteSpace(tmdb.Overview))
            {
                _film.Description = tmdb.Overview;
            }
            changed = true;
        }
        if (credits is not null)
        {
            if (credits.Actors.Count > 0)
            {
                _film.CastCredits = credits.Actors.ToList();
                _film.Cast = string.Join(" / ", credits.Actors.Select(a => a.Name));
            }
            if (string.IsNullOrWhiteSpace(_film.Director) && !string.IsNullOrWhiteSpace(credits.Director))
            {
                _film.Director = credits.Director;
            }
            changed = true;
        }
        if (!changed)
        {
            return;
        }
        BuildCastPanel(_film.Cast, _film.CastCredits);
        DirectorText.Text = string.IsNullOrWhiteSpace(_film.Director) ? "—" : _film.Director;
        if (!string.IsNullOrWhiteSpace(_film.Description))
        {
            DescriptionText.Text = _film.Description;
            DescriptionText.Visibility = Visibility.Visible;
        }
    }

    private void ShowFilm()
    {
        TitleText.Text = _film.Title;
        SideEpisodeTitle.Text = _film.Title;
        EnglishText.Text = _film.En;
        EnglishText.Visibility = string.IsNullOrWhiteSpace(_film.En)
                                 || string.Equals(_film.En, "CONTINUE", StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(_film.En, "LOCAL", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DetailCrumb.Text = $"片库 / {_film.Title}";
        KindText.Text = $"{_film.Kind} / {_film.KindEn.ToUpperInvariant()}";
        MetaText.Text = _film.Meta;
        BackdropImage.Source = _film.BackdropSource ?? _film.PosterSource;
        PosterImage.Source = _film.PosterSource;

        DescriptionText.Text = _film.Description;
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(_film.Description)
            ? Visibility.Collapsed
            : Visibility.Visible;
        QuoteText.Text = _film.Quote;
        QuoteBorder.Visibility = string.IsNullOrWhiteSpace(_film.Quote)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DirectorText.Text = _film.Director;
        WriterText.Text = string.IsNullOrWhiteSpace(_film.Writer) ? "—" : _film.Writer;
        BuildCastPanel(_film.Cast, _film.CastCredits);
        RegionText.Text = _film.Region;
        LanguageText.Text = _film.Language;
        NoteText.Text = _film.Note;
        NoteCard.Visibility = string.IsNullOrWhiteSpace(_film.Note)
            ? Visibility.Collapsed
            : Visibility.Visible;

        FactYear.Text = _film.Year.ToString();
        FactType.Text = _film.FactType;
        FactDuration.Text = _film.FactDuration;
        EpisodeCountText.Text = _film.Episodes > 0
            ? $"共 {_film.Episodes} 集 · 当前第 {_episode} 集"
            : "单片";
        DetailPlayText.Text = _film.Episodes > 0 ? $"悬浮窗播放 · 第 {_episode} 集" : "悬浮窗播放";
        var hasLines = _film.PlayLines.Count > 0;
        DetailRetryButton.Visibility = _film.IsReal && !_detailLoading && !hasLines
            ? Visibility.Visible
            : Visibility.Collapsed;
        LineText.Text = _detailLoading && _film.IsReal
            ? "正在读取订阅源线路…"
            : hasLines
                ? _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)].Name
                : _film.PlayNote ?? "订阅源没有返回播放线路";
        UpdateLineMenu();
        UpdatePlaybackButtonsAvailability();
        var siteName = string.IsNullOrWhiteSpace(_film.SourceName) ? "未知订阅源" : _film.SourceName;
        SourceLineText.Text = _film.IsReal ? siteName : $"{siteName} · {LineText.Text}";
        BuildEpisodes();
        BuildRelated();
        // 打开详情即视为已查看更新：清掉该片的待更新数（同时刷新「我的」入口和列表红点）。
        if (_film.IsReal && _film.PlayLines.Count > 0)
        {
            var latestLine = _film.PlayLines.OrderByDescending(x => x.Episodes.Count).FirstOrDefault();
            if (latestLine is { Episodes.Count: > 0 })
            {
                UpdateReminderService.MarkSeen(
                    _film.RealSiteKey,
                    _film.RealItemId,
                    _film.Title,
                    _film.RemotePosterUrl,
                    latestLine.Episodes.Count,
                    latestLine.Episodes[^1].Name);
            }
        }
        OnFilmShownForPreview();
    }

    /// <summary>
    /// 演员行：外部接口有时返回真实头像和角色名；没有图时用姓名首字兜底。
    /// 点击头像/姓名弹出演员资料与代表作品。
    /// </summary>
    private void BuildCastPanel(string? cast, IReadOnlyList<CastCredit>? credits = null)
    {
        CastPanel.Children.Clear();
        var members = credits is { Count: > 0 }
            ? credits.ToList()
            : SplitCast(cast).Select(name => new CastCredit(name, null, null, null)).ToList();
        if (members.Count == 0)
        {
            CastPanel.Children.Add(new TextBlock
            {
                Text = "—",
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            });
            return;
        }

        foreach (var member in members)
        {
            var name = member.Name;
            var color = CastColors[(name.GetHashCode() & int.MaxValue) % CastColors.Length];
            var avatar = new PersonPicture
            {
                Width = 42,
                Height = 42,
                DisplayName = name,
                Initials = FirstInitial(name),
                Background = new SolidColorBrush(color),
            };
            if (!string.IsNullOrWhiteSpace(member.AvatarUrl))
            {
                _ = LoadCastAvatarAsync(avatar, member.AvatarUrl);
            }

            var label = new TextBlock
            {
                Text = name,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextAlignment = TextAlignment.Center,
                MaxWidth = 68,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var content = new StackPanel
            {
                Width = 72,
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            content.Children.Add(avatar);
            content.Children.Add(label);
            if (!string.IsNullOrWhiteSpace(member.Character))
            {
                content.Children.Add(new TextBlock
                {
                    Text = member.Character,
                    FontSize = 10,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    TextAlignment = TextAlignment.Center,
                    MaxWidth = 68,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            var button = new Button
            {
                Content = content,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Top,
                UseSystemFocusVisuals = true,
            };
            ToolTipService.SetToolTip(button, $"查看 {name} 的资料");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{name}，查看演员资料");
            button.Click += async (_, _) => await ShowActorInfoAsync(member);
            CastPanel.Children.Add(button);
        }
    }

    private async Task ShowActorInfoAsync(CastCredit member)
    {
        var profile = await DoubanCreditsService.LookupCelebrityAsync(member.DoubanId);
        var content = new StackPanel { Spacing = 10, MaxWidth = 500 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var avatar = new PersonPicture
        {
            Width = 64,
            Height = 64,
            DisplayName = member.Name,
            Initials = FirstInitial(member.Name),
            Background = new SolidColorBrush(
                CastColors[(member.Name.GetHashCode() & int.MaxValue) % CastColors.Length]),
        };
        var avatarBitmap = await LoadAvatarBitmapAsync(member.AvatarUrl);
        if (avatarBitmap is not null) avatar.ProfilePicture = avatarBitmap;
        header.Children.Add(avatar);
        var heading = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(new TextBlock
        {
            Text = profile?.Name ?? member.Name,
            FontSize = 21,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["PaperBrush"],
        });
        if (!string.IsNullOrWhiteSpace(profile?.LatinName))
        {
            heading.Children.Add(new TextBlock
            {
                Text = profile!.LatinName,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
        }
        if (!string.IsNullOrWhiteSpace(member.Character))
        {
            heading.Children.Add(new TextBlock
            {
                Text = $"本片角色 · {member.Character}",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            });
        }
        header.Children.Add(heading);
        content.Children.Add(header);

        if (profile is not null)
        {
            foreach (var pair in profile.Info.Take(4))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                row.Children.Add(new TextBlock
                {
                    Text = pair.Key,
                    Width = 64,
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                });
                row.Children.Add(new TextBlock
                {
                    Text = pair.Value,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)Application.Current.Resources["PaperBrush"],
                });
                content.Children.Add(row);
            }
            if (!string.IsNullOrWhiteSpace(profile.ShortInfo))
            {
                content.Children.Add(new TextBlock
                {
                    Text = profile.ShortInfo,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                });
            }
            if (profile.Works.Count > 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "代表作品",
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)Application.Current.Resources["PaperBrush"],
                    Margin = new Thickness(0, 4, 0, 0),
                });
                foreach (var work in profile.Works.Take(10))
                {
                    var meta = string.Join(" · ", new[]
                    {
                        work.Year,
                        work.Rating is null ? null : "★ " + work.Rating,
                        work.Role,
                    }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    content.Children.Add(new TextBlock
                    {
                        Text = meta.Length == 0 ? work.Title : $"{work.Title}\n{meta}",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)Application.Current.Resources["PaperBrush"],
                    });
                }
            }
        }
        else
        {
            content.Children.Add(new TextBlock
            {
                Text = "暂无更多资料",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
        }

        var dialog = new ContentDialog
        {
            Title = "演员资料",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 420,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private static async Task<BitmapImage?> LoadAvatarBitmapAsync(string? avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(avatarUrl)) return null;
        var path = await DoubanCreditsService.CacheAvatarAsync(avatarUrl);
        return path is null ? null : new BitmapImage(new Uri(path));
    }

    private async Task LoadCastAvatarAsync(PersonPicture picture, string? avatarUrl)
    {
        var bitmap = await LoadAvatarBitmapAsync(avatarUrl);
        if (bitmap is null) return;
        DispatcherQueue.TryEnqueue(() => picture.ProfilePicture = bitmap);
    }

    private static List<string> SplitCast(string? cast) =>
        (cast ?? "")
            .Split(
                new[] { ',', '，', '、', '/', '|', ';', '；' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct()
            .ToList();

    private static string FirstInitial(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "?";
        return System.Globalization.StringInfo.GetNextTextElement(trimmed);
    }

    private void UpdateLineMenu()
    {
        LineFlyout.Items.Clear();
        var lines = _film.PlayLines;
        LineDropDown.IsEnabled = lines.Count > 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var item = new MenuFlyoutItem
            {
                Text = lines[i].Name,
                Tag = i,
            };
            item.Click += LineOption_Click;
            LineFlyout.Items.Add(item);
        }
    }

    private void BuildEpisodes()
    {
        _episodeItems.Clear();
        if (_film.PlayLines.Count > 0)
        {
            var line = _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)];
            var count = line.Episodes.Count;
            for (var i = 0; i < count; i++)
            {
                _episodeItems.Add(new EpisodeVm(
                    EpisodeDisplayName(line.Episodes[i].Name, i + 1, count),
                    i + 1 == _episode,
                    _lineIndex,
                    i + 1));
            }
        }
        else if (_film.Episodes > 0)
        {
            for (var n = 1; n <= _film.Episodes; n++)
            {
                _episodeItems.Add(new EpisodeVm($"第 {n:00} 集", n == _episode, _lineIndex, n));
            }
        }
        else
        {
            _episodeItems.Add(new EpisodeVm("正片", true, _lineIndex, 1));
        }
        // 换片/换线/详情返回时，自动翻到当前集所在页（每页 8 集：第 1 集在第 1 页，第 50 集在第 7 页）。
        _episodePage = Math.Clamp((Math.Max(1, _episode) - 1) / EpisodePageSize + 1, 1, TotalEpisodePages);
        RenderEpisodePage();
    }

    private int TotalEpisodePages => Math.Max(1, (_episodeItems.Count + EpisodePageSize - 1) / EpisodePageSize);

    /// <summary>只渲染当前页的 8 个竖排选集项与页码条；翻页不重建整部剧的按钮列表。</summary>
    private void RenderEpisodePage()
    {
        var total = _episodeItems.Count;
        var totalPages = TotalEpisodePages;
        _episodePage = Math.Clamp(_episodePage, 1, totalPages);
        var start = (_episodePage - 1) * EpisodePageSize;
        var take = Math.Clamp(total - start, 0, EpisodePageSize);
        var pageItems = take > 0 ? _episodeItems.GetRange(start, take) : new List<EpisodeVm>();
        EpisodeRepeater.ItemsSource = pageItems;
        // 翻页后列表回到顶部；面板被压矮时尤其需要，避免停在上一页的滚动位置。
        EpisodeScroll?.ChangeView(null, 0, null, true);

        EpisodeCountText.Text = total > 0 ? $"共 {total} 集 · 当前第 {_episode} 集" : "暂无可选剧集";
        EpisodePageInfo.Text = total > 0
            ? $"第 {start + 1}–{start + take} 集 / 共 {total} 集 · 第 {_episodePage} / {totalPages} 页"
            : "暂无可选剧集";
        EpisodePrevButton.IsEnabled = _episodePage > 1;
        EpisodeNextButton.IsEnabled = _episodePage < totalPages;
        EpisodePrevButton.Opacity = _episodePage > 1 ? 1 : 0.35;
        EpisodeNextButton.Opacity = _episodePage < totalPages ? 1 : 0.35;

        EpisodePageButtons.Children.Clear();
        foreach (var page in BuildEpisodePageWindow(_episodePage, totalPages))
        {
            if (page is null)
            {
                EpisodePageButtons.Children.Add(new TextBlock
                {
                    Text = "…",
                    FontSize = 10,
                    Foreground = (Brush)Application.Current.Resources["FaintBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 12,
                    TextAlignment = TextAlignment.Center,
                });
                continue;
            }
            var number = page.Value;
            var button = new Button
            {
                Content = number.ToString(),
                Tag = number,
                Style = (Style)Application.Current.Resources["ChipButtonStyle"],
                Height = 28,
                MinWidth = 28,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(7),
            };
            if (number == _episodePage)
            {
                button.Background = (Brush)Application.Current.Resources["SelectedBrush"];
                button.Foreground = (Brush)Application.Current.Resources["SelectedTextBrush"];
            }
            else
            {
                button.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            }
            button.Click += EpisodePageButton_Click;
            EpisodePageButtons.Children.Add(button);
        }
    }

    /// <summary>页码条：少页全列出；多页只列 当前页±1 + 首尾，其余用省略号，几百集也不会撑爆一行。</summary>
    private static List<int?> BuildEpisodePageWindow(int current, int totalPages)
    {
        var pages = new List<int?>();
        if (totalPages <= 7)
        {
            for (var p = 1; p <= totalPages; p++)
            {
                pages.Add(p);
            }
            return pages;
        }
        var start = Math.Max(2, current - 1);
        var end = Math.Min(totalPages - 1, current + 1);
        if (current <= 3)
        {
            start = 2;
            end = 4;
        }
        else if (current >= totalPages - 2)
        {
            start = totalPages - 3;
            end = totalPages - 1;
        }
        pages.Add(1);
        if (start > 2)
        {
            pages.Add(null);
        }
        for (var p = start; p <= end; p++)
        {
            pages.Add(p);
        }
        if (end < totalPages - 1)
        {
            pages.Add(null);
        }
        pages.Add(totalPages);
        return pages;
    }

    private void EpisodePrev_Click(object sender, RoutedEventArgs e)
    {
        if (_episodePage > 1)
        {
            _episodePage--;
            RenderEpisodePage();
        }
    }

    private void EpisodeNext_Click(object sender, RoutedEventArgs e)
    {
        if (_episodePage < TotalEpisodePages)
        {
            _episodePage++;
            RenderEpisodePage();
        }
    }

    private void EpisodePageButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int page } && page != _episodePage)
        {
            _episodePage = page;
            RenderEpisodePage();
        }
    }

    /// <summary>下载盘线路的剧集名常是整条资源文件名；选集格只显示“正片/集号”（对齐手机端 episodeLabel）。</summary>
    private static string EpisodeDisplayName(string? name, int oneBased, int count)
    {
        var text = (name ?? "").Trim();
        var looksLikeFile = text.Contains(".mp4", StringComparison.OrdinalIgnoreCase)
                            || text.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
                            || text.Contains(".mkv", StringComparison.OrdinalIgnoreCase)
                            || text.Length > 14;
        if (string.IsNullOrWhiteSpace(text) || looksLikeFile)
        {
            return count <= 1 ? "正片" : $"第 {oneBased:00} 集";
        }
        return text;
    }

    private void BuildRelated()
    {
        var related = CatalogStore.Related(_film).Select(f => new PosterVm(f)).ToList();
        RelatedRepeater.ItemsSource = related;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_film.IsReal)
        {
            _ = StartPreviewAsync();
            return;
        }
        var line = _film.PlayLines.Count > 0
            ? _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)]
            : null;
        var episodeIndex = Math.Max(0, _episode - 1);
        AppServices.PendingPlayer = new PlayerRequest
        {
            Film = _film,
            Episode = _episode,
            EpisodeName = line is not null && episodeIndex < line.Episodes.Count
                ? line.Episodes[episodeIndex].Name
                : _film.Episodes > 0 ? $"第 {_episode} 集" : "正片",
            SourceName = _film.SourceName,
            LineIndex = _lineIndex,
            EpisodeIndex = episodeIndex,
        };
        App.MainWindow?.OpenPlayer(AppServices.PendingPlayer);
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_film.PlayLines.Count == 0)
        {
            App.MainWindow?.ShowStatus("还没有可用播放线路，无法下载");
            return;
        }
        if (_film.IsReal && !_film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)].Episodes.Any())
        {
            App.MainWindow?.ShowStatus("当前线路没有可下载的选集");
            return;
        }
        var line = _film.PlayLines[Math.Clamp(_lineIndex, 0, _film.PlayLines.Count - 1)];
        var epIndex = Math.Max(0, _episode - 1);
        var epName = epIndex < line.Episodes.Count ? line.Episodes[epIndex].Name
            : _film.Episodes > 0 ? $"第 {_episode} 集" : "正片";
        App.MainWindow?.ShowStatus("正在解析下载地址…");
        try
        {
            var info = await RealCatalogService.ResolvePlayAsync(_film, _lineIndex, epIndex);
            if (string.IsNullOrWhiteSpace(info.Url))
            {
                App.MainWindow?.ShowStatus("这条线路没有返回可下载地址");
                return;
            }
            if (!OfflineDownloadService.Enqueue($"{_film.Title} · {epName}", info.Url, info.Headers))
            {
                App.MainWindow?.ShowStatus("下载地址无效（仅支持 http/https）");
                return;
            }
            App.MainWindow?.ShowStatus("已加入离线下载队列 · 在「我的 → 离线下载」查看");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("加入下载失败：" + ex.Message);
        }
    }

    private void Episode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not EpisodeVm vm)
        {
            return;
        }
        _lineIndex = Math.Clamp(vm.LineIndex, 0, Math.Max(0, _film.PlayLines.Count - 1));
        _episode = Math.Max(1, vm.EpisodeNumber);
        _film.CurrentEpisode = _episode;
        BuildEpisodes();
        DetailPlayText.Text = _film.Episodes > 0 ? $"悬浮窗播放 · 第 {_episode} 集" : "悬浮窗播放";
        Play_Click(sender, e);
    }

    private void LineOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item ||
            item.Tag is not int index ||
            index < 0 ||
            index >= _film.PlayLines.Count)
        {
            return;
        }
        if (index == _lineIndex)
        {
            return;
        }
        _lineIndex = index;
        _episode = 1;
        _film.CurrentEpisode = 1;
        StopPreview(resetUi: true);
        ShowFilm();
    }

    private async void Fav_Click(object sender, RoutedEventArgs e)
    {
        if (!_film.IsReal)
        {
            App.MainWindow?.ShowStatus("演示片源不能收藏");
            return;
        }
        // 先按乐观更新点亮，落盘失败再回滚 —— 收藏是「随手点」的操作，
        // 不能让用户等一次 DLL 调用的往返才有反馈。
        var wasFavorite = _favorite;
        var removeSourceId = _favoriteSourceId;
        var removeItemId = _favoriteItemId;
        var optimistic = !_favorite;
        ApplyFavoriteVisual(optimistic);
        try
        {
            bool favorited;
            if (wasFavorite && !string.IsNullOrWhiteSpace(removeSourceId) &&
                !string.IsNullOrWhiteSpace(removeItemId))
            {
                await PlaybackStore.RemoveFavoriteAsync(removeSourceId, removeItemId);
                favorited = false;
            }
            else
            {
                favorited = await PlaybackStore.ToggleFavoriteAsync(_film);
            }
            ApplyFavoriteVisual(favorited);
            await SyncFavoriteAsync();
            if (!favorited)
            {
                await UpdateReminderService.PruneAsync();
            }
            App.MainWindow?.ShowStatus(favorited ? "已加入片单" : "已从片单移除");
        }
        catch (Exception ex)
        {
            ApplyFavoriteVisual(!optimistic);
            App.MainWindow?.ShowStatus("收藏失败：" + ex.Message);
        }
    }

    private void ApplyFavoriteVisual(bool favorited)
    {
        _favorite = favorited;
        FavIcon.Glyph = _favorite ? "\uE73E" : "\uE710";
        FavText.Text = _favorite ? "已加入片单" : "加入片单";
        FavButton.BorderBrush = _favorite
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["LineStrongBrush"];
        FavButton.Background = _favorite
            ? (Brush)Application.Current.Resources["AccentSoftBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
    }

    /// <summary>进详情时读一次收藏状态，别让心形按钮和真实数据脱节。</summary>
    private async Task SyncFavoriteAsync()
    {
        if (!_film.IsReal)
        {
            return;
        }
        try
        {
            var currentSource = _film.RealSiteKey ?? "";
            var currentItem = _film.RealItemId ?? "";
            var favorited = await PlaybackStore.IsFavoriteAsync(currentSource, currentItem);
            _favoriteSourceId = currentSource;
            _favoriteItemId = currentItem;
            if (!favorited)
            {
                var alias = CrossSourceAliasStore.FindByTarget(currentSource, currentItem);
                if (alias is not null &&
                    await PlaybackStore.IsFavoriteAsync(alias.OriginSourceId, alias.OriginItemId))
                {
                    favorited = true;
                    _favoriteSourceId = alias.OriginSourceId;
                    _favoriteItemId = alias.OriginItemId;
                }
            }
            ApplyFavoriteVisual(favorited);
        }
        catch
        {
            // 核心不可用时保持默认未收藏外观
        }
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.NavigateRoot("sources");
    }

    private void Related_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not PosterVm vm)
        {
            return;
        }
        // 换片前先把小窗 mpv 停掉并关掉它的壳流连接：否则旧流还挂在 guest 壳的中转服务上，
        // 新详情/新流和旧流叠在一起，夸父盘这类单连接壳流容易让后续 detailContent 超时/卡死。
        StopPreview(resetUi: false);
        App.MainWindow?.OpenFilmDetail(vm.Film.Id);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
        else
        {
            App.MainWindow?.NavigateRoot("home");
        }
    }
}

public sealed class EpisodeVm
{
    public EpisodeVm(string name, bool current, int lineIndex = 0, int episodeNumber = 1)
    {
        Name = name;
        LineIndex = lineIndex;
        EpisodeNumber = episodeNumber;
        Background = current
            ? (Brush)Application.Current.Resources["SelectedBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        Foreground = current
            ? (Brush)Application.Current.Resources["SelectedTextBrush"]
            : (Brush)Application.Current.Resources["MutedBrush"];
        BorderBrush = current
            ? (Brush)Application.Current.Resources["SelectedBrush"]
            : (Brush)Application.Current.Resources["LineBrush"];
    }

    public string Name { get; }
    public int LineIndex { get; }
    public int EpisodeNumber { get; }
    public Brush Background { get; }
    public Brush Foreground { get; }
    public Brush BorderBrush { get; }
}
