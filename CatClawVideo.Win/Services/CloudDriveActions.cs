using System.IO;
using Microsoft.UI.Xaml;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 设置中心 action 卡片的统一分发。
///
/// 不在宿主里按 quark_* / ali_* / pan115_* 写死分支：所有 action 都交给
/// <see cref="TvBoxRuntime.CallActionAsync"/>，由 FishConfig 的原生 <c>Spider.action</c>
/// 处理。原生对话框（含二维码）经 <see cref="SpiderUiHost"/> 渲染后回传 ui-result，
/// 因此 UC、阿里、115、百度、天翼、迅雷、123、光鸭、B站、海报墙、系统设置等
/// 其它源的设置项也自动具备同样的兼容性。
/// </summary>
public static class CloudDriveActions
{
    public static async Task<bool> HandleAsync(FrameworkElement owner, string action, string? siteKey = null)
    {
        var normalized = action.Trim();
        if (normalized.Length == 0)
        {
            return false;
        }

        try
        {
            Trace($"action start site={siteKey ?? "(null)"} action={normalized}");
            await TvBoxRuntime.Instance.CallActionAsync(siteKey, normalized);
            Trace($"action returned action={normalized}");
            return false;
        }
        catch (Exception ex)
        {
            Trace($"action failed action={normalized}: {ex}");
            // 原生 action 失败（依赖缺失 / 站点未装载等）时不要再落回占位说明，
            // 直接把真实错误摊开，便于判断是哪一个源的设置实现不可用。
            await CloudDriveDialog.ShowInfoAsync(owner, "原生设置项", "设置动作没有启动：\n" + ex.Message);
            return false;
        }
    }

    private static void Trace(string text)
    {
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Path.Combine(root, "CatClawVideo", "action.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
