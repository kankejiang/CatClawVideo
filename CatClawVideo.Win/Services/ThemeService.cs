using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Services;

/// <summary>放映厅 / 全黑 / 暖褐三套暗色板 + 浅色纸面。只换界面，不碰影片影像。</summary>
public static class ThemeService
{
    private sealed class Palette
    {
        // 页面底色
        public string Bg { get; init; } = "#FF12100D";
        public string BgDeep { get; init; } = "#FF0E0C0A";
        public string Surface { get; init; } = "#FF1A1612";
        public string Surface2 { get; init; } = "#FF221C16";
        // 文字
        public string Paper { get; init; } = "#FFEFE6D6";
        public string Paper2 { get; init; } = "#FFE4DAC8";
        public string Ink { get; init; } = "#FFF0E9DC";
        public string Muted { get; init; } = "#FFA3988A";
        public string Faint { get; init; } = "#FF756C61";
        // 发丝线
        public string Line { get; init; } = "#1AF0E9DC";
        public string LineStrong { get; init; } = "#2EF0E9DC";
        // 强调色与状态色
        public string Accent { get; init; } = "#FFE7A23E";
        public string AccentDeep { get; init; } = "#FFB87A22";
        public string AccentSoft { get; init; } = "#1FE7A23E";
        public string Ok { get; init; } = "#FF8FA985";
        public string Bad { get; init; } = "#FFC97A63";
        // 选中芯片（暗色底 = 纸张亮块 + 深字；浅色底 = 深墨块 + 米白字）
        public string Selected { get; init; } = "#FFEFE6D6";
        public string SelectedText { get; init; } = "#FF17120C";
        // 片源管理弹层与遮罩
        public string ModalBg { get; init; } = "#FF181410";
        public string ModalScrim { get; init; } = "#CC080604";
        // 关于页玻璃卡片
        public string Glass { get; init; } = "#1AEFE6D6";
        public string GlassBorder { get; init; } = "#28EFE6D6";
        public string GlassSoft { get; init; } = "#0FEFE6D6";
        public string GlassSoftBorder { get; init; } = "#24EFE6D6";
        public string GlassStrong { get; init; } = "#2EEFE6D6";
        public string GlassStrongBorder { get; init; } = "#57EFE6D6";
        public string GlassDivider { get; init; } = "#24A3988A";
        public string ScrimOverlay { get; init; } = "#99000000";
        // 搜索页 Android 冷黑色板
        public string AndroidBg { get; init; } = "#FF07080C";
        public string AndroidSurface { get; init; } = "#FF12151D";
        public string AndroidSurfaceElevated { get; init; } = "#FF181C26";
        public string AndroidSurfaceSunken { get; init; } = "#FF0B0D13";
        public string AndroidHairline { get; init; } = "#14FFFFFF";
        public string AndroidHairlineStrong { get; init; } = "#24FFFFFF";
        public string AndroidTextPrimary { get; init; } = "#FFF3F5F9";
        public string AndroidTextSecondary { get; init; } = "#FF98A1B3";
        public string AndroidTextTertiary { get; init; } = "#FF6B7487";
        public string AndroidBrand { get; init; } = "#FFFF6B35";
        public string AndroidBrandSoft { get; init; } = "#FF2A1912";
        public string AndroidOnBrand { get; init; } = "#FF1A0B03";
        public string AndroidBad { get; init; } = "#FFFF6B6B";
        // WinUI 原生控件覆盖色（TextBox 聚焦 / ToggleSwitch）
        public string TextControlBorderFocused { get; init; } = "#33F0E9DC";
        public string TextControlBackgroundFocused { get; init; } = "#FF221C16";
        public string TextControlForegroundFocused { get; init; } = "#FFF0E9DC";
        public string TextControlPlaceholderForeground { get; init; } = "#FF756C61";
        public string ToggleSwitchFillOn { get; init; } = "#FFB87A22";
        public string ToggleSwitchStrokeOn { get; init; } = "#FFE7A23E";
        public string ToggleSwitchFillOnPointerOver { get; init; } = "#FFC98A2D";
        public string ToggleSwitchStrokeOnPointerOver { get; init; } = "#B3E7A23E";
        public string ToggleSwitchKnobFillOn { get; init; } = "#FFEFE6D6";
        public string ToggleSwitchKnobFillOff { get; init; } = "#FFA3988A";
        public string ToggleSwitchFillOff { get; init; } = "#0A000000";
        public string ToggleSwitchStrokeOff { get; init; } = "#33F0E9DC";
        // 首页「继续观看」水车牌正面信息带渐变
        public string ContinueFront0 { get; init; } = "#FF3A2A18";
        public string ContinueFront1 { get; init; } = "#FF2A2119";
        public string ContinueFront2 { get; init; } = "#FF1F1914";
    }

    private static readonly Dictionary<string, Palette> Palettes = new()
    {
        ["theater"] = new Palette(),
        ["black"] = new Palette
        {
            Bg = "#FF070605",
            BgDeep = "#FF050403",
            Surface = "#FF12100D",
            Surface2 = "#FF191510",
        },
        ["warm"] = new Palette
        {
            Bg = "#FF17110C",
            BgDeep = "#FF120D09",
            Surface = "#FF231A13",
            Surface2 = "#FF2B2118",
        },
        // 浅色：暖米纸底 + 深墨字 + 压暗的琥珀强调色；影像区域由 Media* 令牌保持暗色不变
        ["light"] = new Palette
        {
            Bg = "#FFF4EEE3",
            BgDeep = "#FFEAE2D3",
            Surface = "#FFFBF7F0",
            Surface2 = "#FFEAE2D3",
            Paper = "#FF1F1811",
            Paper2 = "#FF453A2C",
            Ink = "#FF241D14",
            Muted = "#FF6B5F50",
            Faint = "#FF958775",
            Line = "#24221B12",
            LineStrong = "#3D221B12",
            Accent = "#FFB56A14",
            AccentDeep = "#FF8F520D",
            AccentSoft = "#26B56A14",
            Ok = "#FF3E7A4D",
            Bad = "#FFB5432B",
            Selected = "#FF2A2118",
            SelectedText = "#FFF9F2E6",
            ModalBg = "#FFFBF7F0",
            ModalScrim = "#8C0A0806",
            Glass = "#CCFFFFFF",
            GlassBorder = "#26221B12",
            GlassSoft = "#99FFFFFF",
            GlassSoftBorder = "#1F221B12",
            GlassStrong = "#33B56A14",
            GlassStrongBorder = "#80B56A14",
            GlassDivider = "#26221B12",
            ScrimOverlay = "#66000000",
            AndroidBg = "#FFF5F6FA",
            AndroidSurface = "#FFFFFFFF",
            AndroidSurfaceElevated = "#FFEDF0F6",
            AndroidSurfaceSunken = "#FFE4E8F0",
            AndroidHairline = "#14000000",
            AndroidHairlineStrong = "#2E000000",
            AndroidTextPrimary = "#FF141722",
            AndroidTextSecondary = "#FF5B6379",
            AndroidTextTertiary = "#FF8B93A8",
            AndroidBrand = "#FFE85A27",
            AndroidBrandSoft = "#FFFFE9DF",
            AndroidOnBrand = "#FFFFFFFF",
            AndroidBad = "#FFD02B2B",
            TextControlBorderFocused = "#66221B12",
            TextControlBackgroundFocused = "#FFFBF7F0",
            TextControlForegroundFocused = "#FF241D14",
            TextControlPlaceholderForeground = "#FF958775",
            ToggleSwitchFillOn = "#FFB56A14",
            ToggleSwitchStrokeOn = "#FFB56A14",
            ToggleSwitchFillOnPointerOver = "#FFC47A24",
            ToggleSwitchStrokeOnPointerOver = "#B3B56A14",
            ToggleSwitchKnobFillOn = "#FFFFFFFF",
            ToggleSwitchKnobFillOff = "#FF6B5F50",
            ToggleSwitchFillOff = "#14000000",
            ToggleSwitchStrokeOff = "#3D221B12",
            ContinueFront0 = "#FFFBF4EA",
            ContinueFront1 = "#FFF2E8D8",
            ContinueFront2 = "#FFEADFCB",
        },
    };

    public static string Current { get; private set; } = "theater";

    /// <summary>当前是否为浅色色板（播放器等常暗区域据此不跟随翻转，走固定的 Media* 令牌）。</summary>
    public static bool IsLight { get; private set; }

    public static void Apply(string theme)
    {
        if (!Palettes.TryGetValue(theme, out var palette))
        {
            theme = "theater";
            palette = Palettes[theme];
        }
        Current = theme;
        IsLight = theme == "light";

        SetBrush("BgBrush", palette.Bg);
        SetBrush("BgDeepBrush", palette.BgDeep);
        SetBrush("SurfaceBrush", palette.Surface);
        SetBrush("Surface2Brush", palette.Surface2);
        SetBrush("PaperBrush", palette.Paper);
        SetBrush("Paper2Brush", palette.Paper2);
        SetBrush("InkBrush", palette.Ink);
        SetBrush("MutedBrush", palette.Muted);
        SetBrush("FaintBrush", palette.Faint);
        SetBrush("LineBrush", palette.Line);
        SetBrush("LineStrongBrush", palette.LineStrong);
        SetBrush("AccentBrush", palette.Accent);
        SetBrush("AccentDeepBrush", palette.AccentDeep);
        SetBrush("AccentSoftBrush", palette.AccentSoft);
        SetBrush("OkBrush", palette.Ok);
        SetBrush("BadBrush", palette.Bad);
        SetBrush("SelectedBrush", palette.Selected);
        SetBrush("SelectedTextBrush", palette.SelectedText);
        SetBrush("ModalBgBrush", palette.ModalBg);
        SetBrush("ModalScrimBrush", palette.ModalScrim);
        SetBrush("GlassBrush", palette.Glass);
        SetBrush("GlassBorderBrush", palette.GlassBorder);
        SetBrush("GlassSoftBrush", palette.GlassSoft);
        SetBrush("GlassSoftBorderBrush", palette.GlassSoftBorder);
        SetBrush("GlassStrongBrush", palette.GlassStrong);
        SetBrush("GlassStrongBorderBrush", palette.GlassStrongBorder);
        SetBrush("GlassDividerBrush", palette.GlassDivider);
        SetBrush("ScrimOverlayBrush", palette.ScrimOverlay);
        SetBrush("AndroidBgBrush", palette.AndroidBg);
        SetBrush("AndroidSurfaceBrush", palette.AndroidSurface);
        SetBrush("AndroidSurfaceElevatedBrush", palette.AndroidSurfaceElevated);
        SetBrush("AndroidSurfaceSunkenBrush", palette.AndroidSurfaceSunken);
        SetBrush("AndroidHairlineBrush", palette.AndroidHairline);
        SetBrush("AndroidHairlineStrongBrush", palette.AndroidHairlineStrong);
        SetBrush("AndroidTextPrimaryBrush", palette.AndroidTextPrimary);
        SetBrush("AndroidTextSecondaryBrush", palette.AndroidTextSecondary);
        SetBrush("AndroidTextTertiaryBrush", palette.AndroidTextTertiary);
        SetBrush("AndroidBrandBrush", palette.AndroidBrand);
        SetBrush("AndroidBrandSoftBrush", palette.AndroidBrandSoft);
        SetBrush("AndroidOnBrandBrush", palette.AndroidOnBrand);
        SetBrush("AndroidBadBrush", palette.AndroidBad);
        SetBrush("AccentFillColorDefaultBrush", palette.Accent);
        SetBrush("AccentFillColorSecondaryBrush", palette.AccentDeep);
        SetBrush("TextControlBorderBrushFocused", palette.TextControlBorderFocused);
        SetBrush("TextControlBackgroundFocused", palette.TextControlBackgroundFocused);
        SetBrush("TextControlForegroundFocused", palette.TextControlForegroundFocused);
        SetBrush("TextControlPlaceholderForeground", palette.TextControlPlaceholderForeground);
        SetBrush("ToggleSwitchFillOn", palette.ToggleSwitchFillOn);
        SetBrush("ToggleSwitchStrokeOn", palette.ToggleSwitchStrokeOn);
        SetBrush("ToggleSwitchFillOnPointerOver", palette.ToggleSwitchFillOnPointerOver);
        SetBrush("ToggleSwitchStrokeOnPointerOver", palette.ToggleSwitchStrokeOnPointerOver);
        SetBrush("ToggleSwitchKnobFillOn", palette.ToggleSwitchKnobFillOn);
        SetBrush("ToggleSwitchKnobFillOff", palette.ToggleSwitchKnobFillOff);
        SetBrush("ToggleSwitchFillOff", palette.ToggleSwitchFillOff);
        SetBrush("ToggleSwitchStrokeOff", palette.ToggleSwitchStrokeOff);
        SetGradient("ContinueCardFrontBrush", palette.ContinueFront0, palette.ContinueFront1, palette.ContinueFront2);

        ApplyWindowChrome();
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

    private static void ApplyWindowChrome()
    {
        try
        {
            if (Application.Current is App && App.MainWindow is { } window)
            {
                window.RefreshThemeChrome();
            }
        }
        catch
        {
            // 窗口还没搭好时忽略，MainWindow 构造尾声会自己再刷一次
        }
    }

    private static void SetBrush(string key, string color)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            brush.Color = Parse(color);
        }
    }

    private static void SetGradient(string key, string c0, string c1, string c2)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is LinearGradientBrush gradient
            && gradient.GradientStops.Count >= 3)
        {
            gradient.GradientStops[0].Color = Parse(c0);
            gradient.GradientStops[1].Color = Parse(c1);
            gradient.GradientStops[2].Color = Parse(c2);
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