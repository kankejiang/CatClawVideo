using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace CatClawVideo.Win.Services;

/// <summary>
/// TVBox 的 jar 装载预处理：下载订阅里的 spider jar、校验 md5、
/// 把 dex 载荷转成桌面 JVM 能读的 class jar，并补回 Guard 的 assets/ 与门面类。
///
/// <para>TVBox 在 Android 上用 DexClassLoader 直接吃 dex；WinUI 的 JavaBridge
/// 是桌面 JVM，URLClassLoader 读不了 classes.dex。所以必须在交给 bridge 之前
/// 做一次 dex2jar，不能把订阅里的 URL 原样丢给 load。</para>
/// </summary>
internal static class TvBoxJarCache
{
    private static readonly HttpClient Http = new(Ipv4FirstHttp.CreateHandler())
    {
        // 单次下载的超时用 CTS 控制（见 ResolveLocalAsync），这里不再一刀切。
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static readonly ConcurrentDictionary<string, Task<string>> Jobs =
        new(StringComparer.OrdinalIgnoreCase);

    public static Task<string> PrepareAsync(string spec)
    {
        var key = (spec ?? "").Trim();
        if (key.Length == 0)
        {
            return Task.FromResult(TvBoxRuntime.ResolveJarPath());
        }

        return Jobs.GetOrAdd(key, k => PrepareCoreAsync(k));
    }

    /// <summary>
    /// 这个 jar 是不是「ftyguard 加固壳」：真正的爬虫类在 assets/*.guard 里加密，
    /// 靠 ARM64 的 ftyguard_v8.so 在运行时解壳（饭太硬 / 海阔那一族）。
    /// <para>桌面 JVM 没有 ART，也没有 ARM so，只能把壳类实例化出来，壳内部的真实
    /// spider 字段永远是 null —— 表现就是 BaseSpiderGuard.init 抛 NullPointerException。</para>
    /// </summary>
    public static bool LooksLikeNativeGuard(string? specOrPath)
    {
        var local = LocalPathOf(specOrPath);
        if (local is null || !File.Exists(local) || new FileInfo(local).Length == 0)
        {
            return false;
        }
        try
        {
            using var zip = ZipFile.OpenRead(local);
            var hasGuardPayload = zip.Entries.Any(x =>
                x.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
                (x.FullName.EndsWith(".guard", StringComparison.OrdinalIgnoreCase) ||
                 x.FullName.Contains("ftyshinidie", StringComparison.OrdinalIgnoreCase)));
            var hasArmSo = zip.Entries.Any(x =>
                x.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
                x.FullName.Contains("ftyguard", StringComparison.OrdinalIgnoreCase));
            return hasGuardPayload || hasArmSo;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// jar 里是否带了 ARM64/ARM32 的 native 库。
    /// <para><b>为什么必须提前拦</b>：guest 是 x86_64 ART，<c>dlopen</c> 只认 x86_64 ELF
    /// （binfmt 只在 execve 生效，dlopen 不走它）。一旦某个站点触发
    /// <c>com.github.catvod.spider.DexNative</c> 去加载 arm64 的 .so，ART 会把这个类
    /// 永久标记为「初始化失败」（Rejecting re-init on previously-failed class），
    /// 之后**同一座桥上所有站点**的 Spider.init 全部 NullPointerException ——
    /// 实测一次聚合搜索 12 个站全灭，就是这个原因。</para>
    /// <para>ftyguard 加固包是例外：它故意把真实类放在 assets/*.guard，靠 arm64 so
    /// 在 guest 里经 native bridge 解壳，走的是另一条路径（见 LooksLikeNativeGuard）。</para>
    /// </summary>
    public static bool HasForeignAbiNativeLib(string? specOrPath)
    {
        var local = LocalPathOf(specOrPath);
        if (local is null || !File.Exists(local) || new FileInfo(local).Length == 0)
        {
            return false;
        }
        try
        {
            using var zip = ZipFile.OpenRead(local);
            return zip.Entries.Any(x =>
            {
                var n = x.FullName;
                // 标准 Android 布局：lib/<abi>/*.so
                if (n.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) &&
                    n.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                {
                    return n.Contains("/arm64", StringComparison.OrdinalIgnoreCase) ||
                           n.Contains("/armeabi", StringComparison.OrdinalIgnoreCase) ||
                           n.Contains("/arm", StringComparison.OrdinalIgnoreCase);
                }
                return false;
            });
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 壳 jar 的**原始 dex jar**（jars-http 下那份，含 classes.dex）。
    /// ART 通道必须用它：jars-runtime 里是 dex2jar 产出的 .class 包，ART 的 DexClassLoader 不认。
    /// 没有原件（例如只留下运行期 jar）时返回 null。
    /// </summary>
    public static string? RawPathOf(string? specOrPath)
    {
        var local = LocalPathOf(specOrPath);
        if (local is null)
        {
            return null;
        }
        var dir = Path.GetDirectoryName(local) ?? "";
        if (!dir.EndsWith("jars-runtime", StringComparison.OrdinalIgnoreCase))
        {
            return local;
        }
        var name = Path.GetFileName(local);
        var dash = name.IndexOf('-');
        var prefix = dash > 0 ? name[..dash] : name;
        var httpDir = Path.Combine(DataRoot(), "jars-http");
        if (Directory.Exists(httpDir))
        {
            var hit = Directory.EnumerateFiles(httpDir, prefix + "*.jar").FirstOrDefault();
            if (hit is not null)
            {
                return hit;
            }
        }
        return null;
    }

    /// <summary>spec（http 地址或本地路径）对应的本地文件；没下载过返回 null。</summary>
    private static string? LocalPathOf(string? spec)
    {
        var key = (spec ?? "").Trim();
        if (key.Length == 0)
        {
            return null;
        }
        if (!IsHttp(key))
        {
            return File.Exists(key) ? key : null;
        }

        var source = SplitSpec(key).Source;
        try
        {
            var uri = new Uri(source);
            var name = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "spider.jar";
            }
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                name += ".jar";
            }
            var path = Path.Combine(DataRoot(), "jars-http", $"{ShortHash(source)}-{name}");
            if (File.Exists(path))
            {
                return path;
            }
            // 已转换过的运行期 jar 也算（它同样带着 assets/*.guard）
            var runtimeDir = Path.Combine(DataRoot(), "jars-runtime");
            if (Directory.Exists(runtimeDir))
            {
                var prefix = $"{ShortHash(source)}-{name}";
                var hit = Directory.EnumerateFiles(runtimeDir, prefix + "*.jar").FirstOrDefault();
                if (hit is not null)
                {
                    return hit;
                }
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> PrepareCoreAsync(string spec)
    {
        try
        {
            var (source, declaredMd5) = SplitSpec(spec);
            var local = await ResolveLocalAsync(source, declaredMd5).ConfigureAwait(false);
            if (!File.Exists(local))
            {
                return local;
            }

            if (HasClass(local))
            {
                // 已经是转换后的 class jar（或作者直接发的纯 class jar），不用再转
                return local;
            }
            if (!HasDex(local))
            {
                return local;
            }

            var tag = Fingerprint(local);
            var classJar = await ConvertDexAsync(local, tag).ConfigureAwait(false);
            return BuildRuntimeJar(local, classJar, tag);
        }
        catch
        {
            Jobs.TryRemove(spec, out _);
            throw;
        }
    }

    private static (string Source, string Md5) SplitSpec(string spec)
    {
        var marker = spec.IndexOf(";md5;", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return (spec.Trim(), "");
        }
        return (spec[..marker].Trim(), spec[(marker + 5)..].Trim());
    }

    private static async Task<string> ResolveLocalAsync(string source, string declaredMd5)
    {
        if (!IsHttp(source))
        {
            if (File.Exists(source))
            {
                return Path.GetFullPath(source);
            }
            throw new FileNotFoundException($"订阅里的 jar 不存在：{source}");
        }

        var uri = new Uri(source);
        var name = Path.GetFileName(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "spider.jar";
        }
        if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            name += ".jar";
        }

        var dir = Path.Combine(DataRoot(), "jars-http");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{ShortHash(source)}-{name}");

        // 先找本地快照，保证源站不可达时仍能启动
        var candidates = new[]
        {
            path,
            Path.Combine(DataRoot(), "sources", name),
            Path.Combine(AppContext.BaseDirectory, "sources", name),
            Path.Combine(ProjectRoot(), "sources", name),
        };
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate) || new FileInfo(candidate).Length == 0)
            {
                continue;
            }
            if (declaredMd5.Length == 0 || Md5(candidate).Equals(declaredMd5, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Copy(candidate, path, true); } catch { }
                }
                return path;
            }
        }

        var tmp = path + ".part";
        // 源站可能很慢或中途断流（132130.144.xyz 这类慢回源）：卡住的连接 20 秒就掐掉重连，
        // 最多 5 次、总预算 100 秒；md5 不一致也当失败重试（断流会拿到残缺文件）。
        const int maxAttempts = 5;
        var perAttempt = TimeSpan.FromSeconds(20);
        var totalBudget = TimeSpan.FromSeconds(100);
        var started = DateTime.UtcNow;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (attempt > 1 && DateTime.UtcNow - started > totalBudget)
            {
                break;
            }
            try
            {
                using var timeoutCts = new CancellationTokenSource(perAttempt);
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Version = HttpVersion.Version20;
                    request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    request.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.15");
                    using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    await using var input = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                    await using var output = File.Create(tmp);
                    await input.CopyToAsync(output, timeoutCts.Token).ConfigureAwait(false);
                }
                if (declaredMd5.Length > 0 && !Md5(tmp).Equals(declaredMd5, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"jar md5 不一致：{name}");
                }
                File.Move(tmp, path, true);
                return path;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                lastError = ex;
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                if (attempt < maxAttempts)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        throw new InvalidOperationException(
            $"jar 下载失败（重试 {maxAttempts} 次）：{name}：{lastError?.Message ?? "未知错误"}", lastError);
    }

    private static async Task<string> ConvertDexAsync(string rawJar, string tag)
    {
        var bridge = FindBridgeRoot() ?? throw new DirectoryNotFoundException("找不到 JavaBridge 目录");
        var dex2jar = Path.Combine(bridge, "vendor", "dex2jar");
        var bundledJava = Path.Combine(bridge, "jre", "bin", "java.exe");
        if (!Directory.Exists(dex2jar) || !File.Exists(bundledJava))
        {
            throw new FileNotFoundException("找不到 JavaBridge 的 JRE 或 dex2jar");
        }

        var dir = Path.Combine(DataRoot(), "jars-c2j");
        Directory.CreateDirectory(dir);
        var output = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(rawJar)}-{tag}-classes.jar");
        if (File.Exists(output) && new FileInfo(output).Length > 0)
        {
            return output;
        }

        var tempDex = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(rawJar)}-{tag}.dex");
        try
        {
            using (var zip = ZipFile.OpenRead(rawJar))
            {
                var entry = zip.Entries.FirstOrDefault(x =>
                                x.FullName.Equals("classes.dex", StringComparison.OrdinalIgnoreCase))
                            ?? zip.Entries.FirstOrDefault(x =>
                                x.FullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                {
                    throw new InvalidDataException("jar 里没有 classes.dex");
                }
                entry.ExtractToFile(tempDex, true);
            }

            // dex2jar 2.4 在 JDK 21/22 上会因 zipfs 只读异常失败（ReadOnlyFileSystemException）。
            // 先试系统里的 JDK 17（若存在），再退回随包 JRE；这样轻量方案不会因为 bundled JDK
            // 版本而把所有带 classes.dex 的源都判死。
            var javaCandidates = FindDex2JarJavaCandidates(bridge, bundledJava);
            Exception? lastError = null;
            foreach (var java in javaCandidates)
            {
                try
                {
                    TryDelete(output);
                    await RunDex2JarAsync(java, dex2jar, tempDex, output).ConfigureAwait(false);
                    return output;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    TryDelete(output);
                }
            }
            throw new InvalidOperationException(
                $"dex2jar 转换失败（已尝试 {javaCandidates.Count} 个 Java）：{lastError?.Message ?? "未知错误"}",
                lastError);
        }
        finally
        {
            try { File.Delete(tempDex); } catch { }
        }
    }

    private static List<string> FindDex2JarJavaCandidates(string bridge, string bundledJava)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.GetFullPath(path);
            if (File.Exists(full) && seen.Add(full)) candidates.Add(full);
        }

        Add(Environment.GetEnvironmentVariable("CATCLAW_DEX2JAR_JAVA"));
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            Add(Path.Combine(javaHome, "bin", "java.exe"));
        }
        foreach (var root in new[]
                 {
                     @"C:\Program Files\Java",
                     @"C:\Program Files\Eclipse Adoptium",
                     @"C:\Program Files\Microsoft",
                     @"C:\Program Files\Zulu",
                 })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (!dir.Contains("17", StringComparison.OrdinalIgnoreCase) &&
                        !dir.Contains("11", StringComparison.OrdinalIgnoreCase) &&
                        !dir.Contains("jdk8", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    Add(Path.Combine(dir, "bin", "java.exe"));
                }
            }
            catch
            {
            }
        }
        Add(bundledJava);
        return candidates;
    }

    private static async Task RunDex2JarAsync(string java, string dex2jar, string tempDex, string output)
    {
        var psi = new ProcessStartInfo
        {
            FileName = java,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-Xmx2g");
        psi.ArgumentList.Add("-cp");
        psi.ArgumentList.Add(Path.Combine(dex2jar, "*"));
        psi.ArgumentList.Add("com.googlecode.dex2jar.tools.Dex2jarCmd");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(output);
        psi.ArgumentList.Add(tempDex);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("dex2jar 启动失败");
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var error = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
        {
            throw new InvalidOperationException(
                $"dex2jar 失败（exit={process.ExitCode}，{Path.GetFileName(java)}）：{Trim(error)}");
        }
    }

    /// <summary>
    /// runtime jar 的构建逻辑版本。逻辑变更时提升它 → 旧缓存自动失效。
    /// <para>踩过的坑：11-29 生成的 runtime jar 只有 .class，没有从原始 jar 补回
    /// <c>assets/FishGuard-*.so</c> 和 <c>FishGuard.md5</c>。FishGuard 解壳器要从
    /// jar 的 assets 里读这些，拿不到就抛 IllegalStateException，表现是
    /// 「detailContent 失败 / 拿不到播放线路」，而缓存检查只看「文件存在且非空」，
    /// 于是这份坏缓存一直复用，无论怎么重启都好不了。</para>
    /// </summary>
    private const string RuntimeJarBuildTag = "b4";

    private static string BuildRuntimeJar(string rawJar, string classJar, string tag)
    {
        var dir = Path.Combine(DataRoot(), "jars-runtime");
        Directory.CreateDirectory(dir);
        var output = Path.Combine(dir,
            $"{Path.GetFileNameWithoutExtension(rawJar)}-{tag}-{RuntimeJarBuildTag}-runtime.jar");
        if (File.Exists(output) && new FileInfo(output).Length > 0)
        {
            return output;
        }

        var shimDir = Path.Combine(FindBridgeRoot() ?? "", "armlayer", "shim",
            "com", "github", "catvod", "utils");
        var shimFiles = new[]
            {
                Path.Combine(shimDir, "FishNative.class"),
                Path.Combine(shimDir, "ArmLayer.class"),
            }
            .Where(File.Exists)
            .ToList();
        var replace = shimFiles
            .Select(x => "com/github/catvod/utils/" + Path.GetFileName(x))
            .ToHashSet(StringComparer.Ordinal);

        var tmp = output + ".part";
        try
        {
            try { File.Delete(tmp); } catch { }
            using (var target = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                using (var source = ZipFile.OpenRead(classJar))
                {
                    foreach (var entry in source.Entries)
                    {
                        if (replace.Contains(entry.FullName) ||
                            entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        CopyEntry(entry, target);
                    }
                }

                foreach (var shim in shimFiles)
                {
                    var entry = target.CreateEntry("com/github/catvod/utils/" + Path.GetFileName(shim));
                    using var outputStream = entry.Open();
                    using var inputStream = File.OpenRead(shim);
                    inputStream.CopyTo(outputStream);
                }

                using (var raw = ZipFile.OpenRead(rawJar))
                {
                    foreach (var entry in raw.Entries)
                    {
                        if (!entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        CopyEntry(entry, target);
                    }
                }
            }
            File.Move(tmp, output, true);
            return output;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static void CopyEntry(ZipArchiveEntry source, ZipArchive target)
    {
        var entry = target.CreateEntry(source.FullName);
        using var output = entry.Open();
        using var input = source.Open();
        input.CopyTo(output);
    }

    private static bool HasClass(string jar)
    {
        using var zip = ZipFile.OpenRead(jar);
        return zip.Entries.Any(x => x.FullName.EndsWith(".class", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool HasDex(string jar)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            return zip.Entries.Any(x => x.FullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static string Fingerprint(string file)
    {
        var info = new FileInfo(file);
        var head = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))[..16].ToLowerInvariant();
        return $"{info.Length:x}-{head}";
    }

    private static string ShortHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }

    private static string Md5(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(MD5.HashData(stream)).ToLowerInvariant();
    }

    private static bool IsHttp(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
           || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string DataRoot()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ProjectRoot()
        => @"D:\Code\CatClawVideo";

    private static string? FindBridgeRoot()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_JAVABRIDGE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "bridge.jar")))
        {
            return env;
        }
        var bundled = Path.Combine(AppContext.BaseDirectory, "JavaBridge");
        if (File.Exists(Path.Combine(bundled, "bridge.jar")))
        {
            return bundled;
        }
        if (File.Exists(@"D:\Code\CatClawVideo\JavaBridge\bridge.jar"))
        {
            return @"D:\Code\CatClawVideo\JavaBridge";
        }
        return null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static string Trim(string value)
        => value.Length <= 240 ? value.Trim() : value[..240].Trim();
}
