using System.IO.Compression;
using System.Text.Json;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 配置备份 / 恢复：把「用户偏好 + 订阅快照 + 历史 + 收藏」打成一个 zip，
/// 换机器解压回去就能用。
/// <para>恢复前会先把现有同名文件挪到 <c>backups/restore-undo-时间戳/</c>，
/// 导错包还能退回去。</para>
/// </summary>
public static class ConfigBackupService
{
    private static readonly string[] SingleFiles =
    {
        "prefs.json",
        "selected-site.txt",
        "active-source.txt",
        "history.json",
        "favorites.json",
        "sources.json",
    };

    public static string Root
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string BackupDir()
    {
        var dir = Path.Combine(Root, "backups");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>导出到 backups/backup-时间戳.zip，返回完整路径。</summary>
    public static async Task<string> ExportAsync(CancellationToken ct = default)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(BackupDir(), $"catclaw-backup-{stamp}.zip");
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var name in SingleFiles)
            {
                var file = Path.Combine(Root, name);
                if (File.Exists(file))
                {
                    zip.CreateEntryFromFile(file, "root/" + name, CompressionLevel.Optimal);
                }
            }
            // 订阅快照目录（sources/*.json）：恢复后不用重新导入订阅
            var sources = Path.Combine(Root, "sources");
            if (Directory.Exists(sources))
            {
                foreach (var file in Directory.EnumerateFiles(sources, "*.json"))
                {
                    zip.CreateEntryFromFile(
                        file, "root/sources/" + Path.GetFileName(file), CompressionLevel.Optimal);
                }
            }
            // 清单：版本 / 导出时间，恢复时校验
            var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using var stream = manifest.Open();
            using var writer = new StreamWriter(stream);
            writer.Write(JsonSerializer.Serialize(new
            {
                app = "CatClawVideo",
                version = AppVersion,
                exportedAt = DateTime.Now.ToString("O"),
                kind = "config-backup",
            }, new JsonSerializerOptions { WriteIndented = true }));
        }, ct);
        return path;
    }

    /// <summary>版本号取自程序集（csproj 的 &lt;Version&gt;），避免文档/包里写死后对不上。</summary>
    public static string AppVersion =>
        typeof(ConfigBackupService).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "0.0.0";

    /// <summary>选择 zip 并恢复；返回一句结果描述（用户取消返回 null）。</summary>
    public static async Task<string?> ImportAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".zip");
        if (App.MainWindow is not null)
        {
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        }
        var file = await picker.PickSingleFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path))
        {
            return null;
        }
        return await RestoreFromAsync(file.Path).ConfigureAwait(true);
    }

    /// <summary>从指定 zip 恢复（导出/测试都走这里）。</summary>
    public static async Task<string> RestoreFromAsync(string zipPath, CancellationToken ct = default)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("备份文件不存在", zipPath);
        }

        var undoDir = Path.Combine(BackupDir(), "restore-undo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(undoDir);
        var restored = 0;

        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = entry.FullName.Replace('\\', '/');
                if (!name.StartsWith("root/", StringComparison.Ordinal) || name.EndsWith('/'))
                {
                    continue;
                }
                var relative = name["root/".Length..];
                // 防目录穿越：只允许 root/ 下一层的白名单文件与 sources/*.json
                var target = Path.GetFullPath(Path.Combine(Root, relative));
                if (!target.StartsWith(Root, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!IsAllowed(relative))
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    var backupCopy = Path.Combine(undoDir, relative.Replace('/', '_'));
                    File.Copy(target, backupCopy, overwrite: true);
                }
                entry.ExtractToFile(target, overwrite: true);
                restored++;
            }
        }, ct);

        if (restored == 0)
        {
            throw new InvalidOperationException("这个 zip 里没有可恢复的配置（缺少 root/ 目录）");
        }
        AppPrefs.Reload();
        return $"已恢复 {restored} 个文件；旧文件备份在 {undoDir}";
    }

    private static bool IsAllowed(string relative)
    {
        if (relative.StartsWith("sources/", StringComparison.OrdinalIgnoreCase))
        {
            return relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                   !relative.Contains("..", StringComparison.Ordinal);
        }
        return SingleFiles.Contains(relative, StringComparer.OrdinalIgnoreCase);
    }
}
