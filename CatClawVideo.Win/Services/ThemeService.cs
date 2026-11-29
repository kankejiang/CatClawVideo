using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Services;

/// <summary>放映厅 / 全黑 / 暖褐三套界面色板。只换界面，不碰影片影像。</summary>
public static class ThemeService
{
    private static readonly Dictionary<string, (string Bg, string BgDeep, string Surface, string Surface2)> Palettes = new()
    {
        ["theater"] = ("#FF12100D", "#FF0E0C0A", "#FF1A1612", "#FF221C16"),
        ["black"] = ("#FF070605", "#FF050403", "#FF12100D", "#FF191510"),
        ["warm"] = ("#FF17110C", "#FF120D09", "#FF231A13", "#FF2B2118"),
    };

    public static string Current { get; private set; } = "theater";

    public static void Apply(string theme)
    {
        if (!Palettes.TryGetValue(theme, out var palette))
        {
            theme = "theater";
            palette = Palettes[theme];
        }
        Current = theme;

        SetBrush("BgBrush", palette.Bg);
        SetBrush("BgDeepBrush", palette.BgDeep);
        SetBrush("SurfaceBrush", palette.Surface);
        SetBrush("Surface2Brush", palette.Surface2);
        Persist(theme);
    }

    public static string LoadSaved()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo", "ui-theme.txt");
            if (File.Exists(path))
            {
                var value = File.ReadAllText(path).Trim();
                if (Palettes.ContainsKey(value))
                {
                    Current = value;
                    return value;
                }
            }
        }
        catch
        {
            // 读不到就用默认放映厅
        }
        return "theater";
    }

    private static void SetBrush(string key, string color)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            brush.Color = Parse(color);
        }
    }

    private static Windows.UI.Color Parse(string hex)
    {
        var text = hex.TrimStart('#');
        return ColorHelper.FromArgb(
            byte.Parse(text.Substring(0, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(text.Substring(2, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(text.Substring(4, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(text.Substring(6, 2), System.Globalization.NumberStyles.HexNumber));
    }

    private static void Persist(string theme)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo");
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "ui-theme.txt"), theme);
        }
        catch
        {
            // 空壳阶段允许不持久化
        }
    }
}
