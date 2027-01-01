using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace CatClawVideo.Win.Pages;

/// <summary>本地文件：选文件夹 → 扫视频 → 直接播（mpv 吃本地路径，不用起桥）。</summary>
public sealed partial class LocalFilesPage : Page
{
    private static readonly string[] VideoExtensions =
    {
        ".mp4", ".m4v", ".mkv", ".avi", ".rmvb", ".rm", ".wmv", ".mov", ".webm", ".flv",
        ".ts", ".m2ts", ".mpg", ".mpeg", ".iso",
    };

    private List<LocalVideo> _videos = new();
    private bool _scanning;

    public LocalFilesPage()
    {
        InitializeComponent();
        Loaded += LocalFilesPage_Loaded;
    }

    private async void LocalFilesPage_Loaded(object sender, RoutedEventArgs e)
    {
        var saved = AppPrefs.Current.LocalFolder;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
        {
            await ScanAsync(saved);
        }
        else
        {
            EmptyState.Visibility = Visibility.Visible;
        }
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        if (App.MainWindow is not null)
        {
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        }
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null || string.IsNullOrWhiteSpace(folder.Path))
        {
            return;
        }
        AppPrefs.Current.LocalFolder = folder.Path;
        AppPrefs.Save();
        await ScanAsync(folder.Path);
    }

    private async Task ScanAsync(string folder)
    {
        if (_scanning)
        {
            return;
        }
        _scanning = true;
        ScanRing.IsActive = true;
        ScanRing.Visibility = Visibility.Visible;
        FolderText.Text = folder;
        LocalIntro.Text = "正在扫描…";
        try
        {
            var videos = await Task.Run(() => ScanDirectory(folder));
            _videos = videos;
            RenderRows();
            LocalIntro.Text = videos.Count == 0
                ? "这个文件夹里没有找到视频文件（支持 mp4/mkv/avi/ts/rmvb 等）。"
                : $"找到 {videos.Count} 个视频 · 共 {FormatSize(videos.Sum(v => v.Size))}";
            EmptyState.Visibility = videos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LocalIntro.Text = "扫描失败：" + ex.Message;
        }
        finally
        {
            _scanning = false;
            ScanRing.IsActive = false;
            ScanRing.Visibility = Visibility.Collapsed;
        }
    }

    private static List<LocalVideo> ScanDirectory(string folder)
    {
        var list = new List<LocalVideo>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 4,
            AttributesToSkip = FileAttributes.System,
        };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            var ext = Path.GetExtension(file);
            if (!VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                var info = new FileInfo(file);
                list.Add(new LocalVideo(
                    Path.GetFileNameWithoutExtension(file),
                    file,
                    info.Length,
                    info.LastWriteTime));
            }
            catch
            {
                // 单个文件读不到不影响整次扫描
            }
            if (list.Count >= 2000)
            {
                break;
            }
        }
        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private void RenderRows()
    {
        FileList.Children.Clear();
        foreach (var video in _videos)
        {
            var title = new TextBlock
            {
                Text = video.Title,
                FontSize = 14,
                Foreground = (Brush)Application.Current.Resources["PaperBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var sub = new TextBlock
            {
                Text = $"{Path.GetFileName(video.Path)} · {FormatSize(video.Size)} · {video.Modified:yyyy-MM-dd}",
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 9.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var text = new StackPanel();
            text.Children.Add(title);
            text.Children.Add(sub);

            var play = new Button
            {
                Content = "播放",
                Style = Application.Current.Resources["SmallGhostButtonStyle"] as Style,
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            play.Click += (_, _) => Play(video);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);
            Grid.SetColumn(play, 1);
            grid.Children.Add(play);

            FileList.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["SurfaceBrush"],
                BorderBrush = (Brush)Application.Current.Resources["LineBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 11, 14, 11),
                Child = grid,
            });
        }
    }

    private void Play(LocalVideo video)
    {
        var film = new Film
        {
            Id = "local-" + video.Path.GetHashCode().ToString("x8"),
            Title = video.Title,
            En = "LOCAL",
            Kind = "本地",
            KindEn = "LOCAL",
            SourceName = "本地文件",
            Duration = FormatSize(video.Size),
        };
        CatalogStore.Register(film);
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = 1,
            EpisodeName = "本地文件",
            SourceName = "本地文件",
            Info = new PlayInfoDto
            {
                Title = video.Title,
                Url = video.Path,
                Note = "本地文件",
            },
        });
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
        else
        {
            App.MainWindow?.NavigateRoot("library");
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024.0 / 1024 / 1024:0.0} GB";
        }
        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / 1024.0 / 1024:0} MB";
        }
        return $"{Math.Max(1, bytes / 1024)} KB";
    }

    private sealed record LocalVideo(string Title, string Path, long Size, DateTime Modified);
}
