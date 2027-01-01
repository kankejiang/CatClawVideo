using System.ComponentModel;
using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.Text;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 直播页用到的颜色快捷入口：统一从应用主题资源取色，
/// 与「深夜放映厅」（暖炭黑 + 纸张 + 单点琥珀）保持一致。
/// </summary>
internal static class LivePagePalette
{
    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public static Brush Surface => Res("MediaSurfaceBrush");
    public static Brush Surface2 => Res("MediaSurface2Brush");
    public static Brush Paper => Res("MediaPaperBrush");
    public static Brush Paper2 => Res("MediaPaper2Brush");
    public static Brush Muted => Res("MediaMutedBrush");
    public static Brush Faint => Res("MediaFaintBrush");
    public static Brush Accent => Res("MediaAccentBrush");
    public static Brush DarkInk => Res("DarkInkBrush");
    public static Brush Line => Res("MediaLineBrush");
    public static Brush LineStrong => Res("MediaLineStrongBrush");

    public static readonly SolidColorBrush Clear = new(Colors.Transparent);
    public static readonly SolidColorBrush AccentSoft = new(ColorHelper.FromArgb(0x26, 0xE7, 0xA2, 0x3E));
    public static readonly SolidColorBrush AccentBorder = new(ColorHelper.FromArgb(0x59, 0xE7, 0xA2, 0x3E));
    public static readonly SolidColorBrush AccentBorderSoft = new(ColorHelper.FromArgb(0x47, 0xE7, 0xA2, 0x3E));

    private static LinearGradientBrush? _selectedRow;

    /// <summary>选中频道行：左侧 18% 琥珀 → 右侧 4% 的微亮渐变。</summary>
    public static LinearGradientBrush SelectedRowBackground => _selectedRow ??= CreateSelectedRow();

    private static LinearGradientBrush CreateSelectedRow()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x30, 0xE7, 0xA2, 0x3E), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x0A, 0xE7, 0xA2, 0x3E), Offset = 1 });
        return brush;
    }
}

/// <summary>频道徽标（36 / 72 两档）的主字字号：与 Android ChannelEmblem 的档位保持一致。</summary>
internal static class LiveEmblemText
{
    public static bool IsNumeric(string top, string main)
        => top.Length > 0 && main.Length > 0 && main.All(ch => char.IsDigit(ch) || ch == '+' || ch == 'K');

    public static double MainSize(string top, string main, bool large)
    {
        if (IsNumeric(top, main))
        {
            return main.Length <= 1 ? (large ? 29 : 19) : (large ? 23 : 15);
        }
        return main.Length switch
        {
            0 => large ? 20 : 12,
            1 => large ? 28 : 19,
            2 => large ? 17 : 12.5,
            3 => large ? 14 : 10,
            _ => large ? 12 : 9,
        };
    }
}

/// <summary>
/// 频道列表行：选中态 / 收藏态变化时只发通知、不重建 ItemsSource，从而保住列表滚动位置。
/// </summary>
public sealed class ChannelVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isFavorite;

    public ChannelVm(LiveChannel channel, int number, bool favorite)
    {
        Channel = channel;
        Number = number;
        _isFavorite = favorite;
        var spec = LiveVisuals.Emblem(channel.Name, channel.Group);
        EmblemTop = spec.Top;
        EmblemMain = spec.Main;
        EmblemMainSize = LiveEmblemText.MainSize(spec.Top, spec.Main, large: false);
        EmblemBackground = LiveVisuals.EmblemBackground(channel.Name, channel.Group);
    }

    public LiveChannel Channel { get; }

    /// <summary>展平后的全频道序号（1 起）；筛选后行号仍保持原序号。</summary>
    public int Number { get; }

    public string No => Number.ToString("00");
    public string Name => Channel.Name;
    public string Meta => $"{Channel.Group} · {Channel.Urls.Count} 条线路";

    public string EmblemTop { get; }
    public string EmblemMain { get; }
    public double EmblemMainSize { get; }
    public SolidColorBrush EmblemBackground { get; }

    public Visibility EmblemTopVisibility
        => string.IsNullOrEmpty(EmblemTop) ? Visibility.Collapsed : Visibility.Visible;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }
            _isSelected = value;
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(RowBackground));
            OnPropertyChanged(nameof(RowBorderBrush));
            OnPropertyChanged(nameof(AccentBarVisibility));
            OnPropertyChanged(nameof(NameBrush));
            OnPropertyChanged(nameof(NoBrush));
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
            {
                return;
            }
            _isFavorite = value;
            OnPropertyChanged(nameof(IsFavorite));
            OnPropertyChanged(nameof(StarGlyph));
            OnPropertyChanged(nameof(StarBrush));
            OnPropertyChanged(nameof(FavoriteAutomationName));
        }
    }

    public Brush RowBackground => IsSelected ? LivePagePalette.SelectedRowBackground : LivePagePalette.Clear;
    public Brush RowBorderBrush => IsSelected ? LivePagePalette.AccentBorder : LivePagePalette.Clear;
    public Visibility AccentBarVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
    public Brush NameBrush => IsSelected ? LivePagePalette.Paper : LivePagePalette.Paper2;
    public Brush NoBrush => IsSelected ? LivePagePalette.Accent : LivePagePalette.Faint;
    public string StarGlyph => IsFavorite ? "\uE735" : "\uE734";
    public Brush StarBrush => IsFavorite ? LivePagePalette.Accent : LivePagePalette.Faint;

    public string FavoriteAutomationName
        => (IsFavorite ? "取消收藏频道：" : "收藏频道：") + Name;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>节目单行（右侧今日节目单与「全部节目单」弹层共用一份模板）。</summary>
public sealed class EpgRowVm
{
    public string StartText { get; init; } = "";
    public string EndText { get; init; } = "";
    public string Title { get; init; } = "";
    public string AutomationName { get; init; } = "";

    public Brush RowBackground { get; init; } = LivePagePalette.Clear;
    public Brush RowBorderBrush { get; init; } = LivePagePalette.Clear;

    public Brush StartBrush { get; init; } = LivePagePalette.Muted;
    public Brush EndBrush { get; init; } = LivePagePalette.Faint;
    public Brush TitleBrush { get; init; } = LivePagePalette.Paper2;
    public FontWeight TitleWeight { get; init; } = FontWeights.Normal;

    public string BadgeText { get; init; } = "";
    public Visibility BadgeVisibility { get; init; } = Visibility.Collapsed;
    public Brush BadgeBackground { get; init; } = LivePagePalette.Clear;
    public Brush BadgeBorderBrush { get; init; } = LivePagePalette.Clear;
    public Brush BadgeForeground { get; init; } = LivePagePalette.Faint;

    public Visibility ProgressVisibility { get; init; } = Visibility.Collapsed;
    public double ProgressValue { get; init; }

    /// <summary>对应的节目对象；已播且当前频道可回看时点击触发回看。</summary>
    public LiveProgram? Program { get; init; }
    public bool CanCatchup { get; init; }
}
