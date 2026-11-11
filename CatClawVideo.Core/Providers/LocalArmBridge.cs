using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CatClawVideo.Core.Providers;

/// <summary>
/// 「轻量 ARM 层」本地后端：直接在本机用 JRE 跑爬虫桥（bridge.Server --listen），
/// 让桌面端像连模拟器里的桥一样连 127.0.0.1:&lt;port&gt;，不需要 Android 模拟器。
///
/// <para>开关：环境变量 <c>CATCLAW_ARM_BRIDGE=1</c>。可选：
/// <c>CATCLAW_ARM_JAVA</c>（java.exe 路径）、<c>CATCLAW_ARM_BRIDGE_JAR</c>（bridge.jar 路径）。</para>
///
/// <para>注意：这是**实验性**后端。已知能力是首页（homeContent），
/// 详情/播放受爬虫壳的准入限制，多数站点拿不到内容。见 JavaBridge/armlayer/结论与交付.md。</para>
/// </summary>
public static class LocalArmBridge
{
    private static Process? _proc;
    private static readonly object Gate = new();
    /// <summary>启动串行化：并发调用（首页探测一次就可能触发多个）会各起一个 java，
    /// 只有第一个能绑上端口，其余全 BindException（2026-11-11 实测日志里连刷 4 条）。</summary>
    private static readonly SemaphoreSlim StartLock = new(1, 1);

    /// <summary>界面开关（null = 未设置，回落到环境变量）。</summary>
    public static bool? ForceEnabled;

    /// <summary>本次运行里本地层启动失败过、已经回落到模拟器（给日志/提示用）。</summary>
    public static bool FellBackToEmulator { get; internal set; }

    /// <summary>是否启用了本地 ARM 层后端（界面开关优先，其次环境变量）。</summary>
    public static bool Enabled =>
        ForceEnabled ?? (Environment.GetEnvironmentVariable("CATCLAW_ARM_BRIDGE") is "1" or "true" or "yes");

    /// <summary>启动（或复用）本地桥并等到端口可连接。成功返回 true。</summary>
    public static async Task<bool> TryStartAsync(int port, Action<string>? log = null, CancellationToken ct = default)
    {
        if (!Enabled) return false;
        lock (Gate) { if (_proc is { HasExited: false }) return true; }
        await StartLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await TryStartCoreAsync(port, log, ct).ConfigureAwait(false);
        }
        finally { StartLock.Release(); }
    }

    private static async Task<bool> TryStartCoreAsync(int port, Action<string>? log, CancellationToken ct)
    {

        var java = Environment.GetEnvironmentVariable("CATCLAW_ARM_JAVA") ?? FindJava();
        var jar = Environment.GetEnvironmentVariable("CATCLAW_ARM_BRIDGE_JAR") ?? FindBridgeJar();
        if (java is null || jar is null)
        {
            log?.Invoke("[arm] 找不到 java 或 bridge.jar，回落到模拟器方案");
            return false;
        }

        var mine = BuildToken(jar);
        // ① 端口已在监听但还没回 pong（JRE 正在预热类）时**绝不能另起一个 java** ——
        //    后来的全 BindException（2026-11-11 实测一轮刷 4 条）。
        if (await CanConnectAsync(port, ct).ConfigureAwait(false))
        {
            for (var i = 0; i < 40; i++)
            {
                var b = await PingBuildAsync(port, ct).ConfigureAwait(false);
                if (b is not null)
                {
                    if (b == mine) { log?.Invoke($"[arm] 127.0.0.1:{port} 已有同版爬虫桥（{b}），直接复用"); return true; }
                    log?.Invoke($"[arm] 端口上的桥是旧版（{b} ≠ {mine}），先停掉再起");
                    KillStaleBridge(log);
                    break;
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
        // ② 真回了 pong 才算已有桥（adb forward 也能 connect，但不是我们的）
        if (await PingAsync(port, ct).ConfigureAwait(false))
        {
            log?.Invoke($"[arm] 127.0.0.1:{port} 已有爬虫桥，直接复用");
            return true;
        }
        // 腾端口：删掉可能残留的 adb forward（本地模式下不需要它）
        try
        {
            var adb = Environment.GetEnvironmentVariable("CATCLAW_ADB") ?? "adb";
            var rp = Process.Start(new ProcessStartInfo(adb, $"-s any forward --remove tcp:{port}")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            rp?.WaitForExit(3000);
        }
        catch { }

        try
        {
            var psi = new ProcessStartInfo(java)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                WorkingDirectory = Path.GetDirectoryName(jar)!,
            };
            psi.ArgumentList.Add("-Dcatclaw.build=" + BuildToken(jar));
            psi.ArgumentList.Add("-Dcatclaw.loadlog=1");
            psi.ArgumentList.Add("-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1");
            psi.ArgumentList.Add("-Dcatclaw.gates=com.github.catvod.spider.merge.A.N1#C," +
                                 "com.github.catvod.spider.FishCrypto#businessReady," +
                                 "com.github.catvod.spider.FishCrypto#k," +
                                 "com.github.catvod.spider.FishCrypto#l," +
                                 "com.github.catvod.spider.FishCrypto#n," +
                                 "com.github.catvod.spider.merge.A.z1#c");
            // ★ 2026-11-11 修：这三条原来是**开发机绝对路径**（/mnt/d/Code/…），
            //   安装到别的机器上必然不存在 ⇒ 桥起不来 ⇒ 静默回落到模拟器。
            //   现在优先用随包分发的 JavaBridge/armlayer/，找不到才退回旧默认值。
            psi.ArgumentList.Add("-Darmlayer.qemu=" + ArmRuntime("qemu-aarch64-static",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_QEMU"),
                "/mnt/d/Code/CatClawVideo/JavaBridge/qemu-src/art/qemu-aarch64-static"));
            psi.ArgumentList.Add("-Darmlayer.sysroot=" + ArmRuntime("sysroot",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_SYSROOT"),
                "/mnt/d/Code/.armlayer/sysroot"));
            psi.ArgumentList.Add("-Darmlayer.host=" + ArmRuntime("jnihost_arm64",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_HOST"),
                "/mnt/d/Code/.armlayer/jnihost_arm64"));
            psi.ArgumentList.Add("-cp");
            psi.ArgumentList.Add(ClassPath(jar));
            psi.ArgumentList.Add("bridge.Server");
            psi.ArgumentList.Add($"--listen={port}");

            var proc = Process.Start(psi);
            if (proc is null) return false;
            lock (Gate) _proc = proc;
            proc.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) log?.Invoke("[arm] " + e.Data); };
            proc.BeginErrorReadLine();
            RememberBridgePid(proc.Id);

            // ★ 2026-11-11：这里的等待**不再跟随调用方的 ct**。
            //   上层的首页探测只有 ~25s 预算，冷启动 JRE + 装载类很容易超；一旦 ct 触发，
            //   Task.Delay 抛 TaskCanceledException ⇒ 整个轻量层被判定“不可用”⇒ 回落模拟器
            //   （实测：22:42 那次就是这样，日志里一行是"A task was canceled"）。
            //   桥是长生命周期资源：这次没等到就让它继续起，下一次调用自然命中。
            var deadline = Environment.TickCount64 + 90_000;
            while (Environment.TickCount64 < deadline)
            {
                if (await PingAsync(port, CancellationToken.None).ConfigureAwait(false))
                {
                    log?.Invoke($"[arm] 本地爬虫桥就绪：127.0.0.1:{port}");
                    return true;
                }
                if (proc.HasExited) { log?.Invoke($"[arm] 桥进程退出，code={proc.ExitCode}"); return false; }
                try { await Task.Delay(500).ConfigureAwait(false); }
                catch { break; }
                if (ct.IsCancellationRequested) { log?.Invoke("[arm] 调用方已取消等待，桥继续在后台启动"); return false; }
            }
            log?.Invoke("[arm] 等待本地桥超时");
            return false;
        }
        catch (Exception ex)
        {
            log?.Invoke("[arm] 启动失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>停掉由本类拉起的桥进程（退出时调用）。</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
            _proc = null;
        }
    }

    private static string ClassPath(string jar)
    {
        var dir = Path.GetDirectoryName(jar)!;
        var deps = new[] { "org-json.jar", "gson.jar", "okhttp3.jar", "okio.jar", "kotlin-stdlib.jar", "asm-9.5.jar" };
        var parts = new System.Collections.Generic.List<string>();
        foreach (var d in deps)
        {
            var p = Path.Combine(dir, "vendor", "deps", d);
            if (File.Exists(p)) parts.Add(p);
        }
        parts.Add(jar);
        return string.Join(Path.PathSeparator, parts);
    }

    /// <summary>发一条 {"op":"ping"} 并等 pong —— 确认对面真是爬虫桥。</summary>
    private static async Task<bool> PingAsync(int port, CancellationToken ct)
    {
        try
        {
            using var c = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            await c.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            await using var ns = c.GetStream();
            var req = System.Text.Encoding.UTF8.GetBytes("{\"id\":0,\"op\":\"ping\"}\n");
            await ns.WriteAsync(req, cts.Token).ConfigureAwait(false);
            var buf = new byte[512];
            var n = await ns.ReadAsync(buf, cts.Token).ConfigureAwait(false);
            if (n <= 0) return false;
            var text = System.Text.Encoding.UTF8.GetString(buf, 0, n);
            return text.Contains("pong", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task<bool> CanConnectAsync(int port, CancellationToken ct)
    {
        try
        {
            using var c = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(700);
            await c.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    /// <summary>给别的模块复用（dex→class 转换要用同一个 JRE）。</summary>
    public static string? FindJavaForTools() => Environment.GetEnvironmentVariable("CATCLAW_ARM_JAVA") ?? FindJava();

    /// <summary>同上：找随包的 bridge.jar（转换要用它同级的 vendor/dex2jar）。</summary>
    public static string? FindBridgeJarForTools() => Environment.GetEnvironmentVariable("CATCLAW_ARM_BRIDGE_JAR") ?? FindBridgeJar();

    private static string? FindJava()
    {
        foreach (var root in Candidates())
        {
            var p = Path.Combine(root, "JavaBridge", "jre", "bin", "java.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string? FindBridgeJar()
    {
        foreach (var root in Candidates())
        {
            var p = Path.Combine(root, "JavaBridge", "bridge.jar");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// 解析 ARM 运行时文件：环境变量 → 随包 `JavaBridge/armlayer/` → 旧开发机默认值。
    /// 随包的 Windows 路径会转成 WSL 路径（/mnt/d/…），因为 jnihost 是 ELF、只能由 wsl 里的 qemu 执行。
    /// </summary>
    private static string ArmRuntime(string name, string? env, string devDefault)
    {
        if (!string.IsNullOrEmpty(env)) return env!;
        var jb = FindJavaBridgeDir();
        if (jb is not null)
        {
            var p = Path.Combine(jb, "armlayer", name);
            if (File.Exists(p) || Directory.Exists(p)) return ToWslPath(p);
        }
        return devDefault;
    }

    /// <summary>Windows 路径 → WSL 路径（D:\a\b → /mnt/d/a/b）；已经是 / 开头就原样返回。</summary>
    private static string ToWslPath(string path)
    {
        if (path.StartsWith("/")) return path;
        if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0]))
        {
            var sb = new System.Text.StringBuilder("/mnt/");
            sb.Append(char.ToLowerInvariant(path[0]));
            for (var i = 2; i < path.Length; i++) sb.Append(path[i] == '\\' ? '/' : path[i]);
            return sb.ToString();
        }
        return path;
    }

    private static string? FindJavaBridgeDir()
    {
        foreach (var root in Candidates())
        {
            var p = Path.Combine(root, "JavaBridge");
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    private static System.Collections.Generic.IEnumerable<string> Candidates()
    {
        yield return AppContext.BaseDirectory;
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && cur.Parent is not null; i++)
        {
            cur = cur.Parent;
            yield return cur.FullName;
            var sub = Path.Combine(cur.FullName, "CatClawVideo");
            if (Directory.Exists(sub)) yield return sub;
        }
    }
    /// <summary>bridge.jar 的指纹（最后写入时刻 ticks）：跨版本一定不同。</summary>
    private static string BuildToken(string jar)
    {
        try { return new FileInfo(jar).LastWriteTimeUtc.Ticks.ToString("x"); }
        catch { return "0"; }
    }

    /// <summary>ping 并取回对方声明的 build；旧版桥只回 "pong" → "legacy"。</summary>
    private static async Task<string?> PingBuildAsync(int port, CancellationToken ct)
    {
        try
        {
            using var c = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);
            await c.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            await using var ns = c.GetStream();
            var req = System.Text.Encoding.UTF8.GetBytes("{\"id\":0,\"op\":\"ping\"}\n");
            await ns.WriteAsync(req, cts.Token).ConfigureAwait(false);
            var buf = new byte[256];
            var n = await ns.ReadAsync(buf, cts.Token).ConfigureAwait(false);
            if (n <= 0) return null;
            var text = System.Text.Encoding.UTF8.GetString(buf, 0, n);
            if (!text.Contains("pong", StringComparison.OrdinalIgnoreCase)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(text, "pong\\s+(\\S+)");
            return m.Success ? m.Groups[1].Value : "legacy";
        }
        catch { return null; }
    }

    private static string BridgePidFile()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "CatClawVideo.debug");
        if (!Directory.Exists(dir))
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CatClawVideo");
        return Path.Combine(dir, "arm-bridge.pid");
    }

    /// <summary>把本次拉起的桥进程号写下来（下次启动据此停旧桥）。</summary>
    private static void RememberBridgePid(int pid)
    {
        try { File.WriteAllText(BridgePidFile(), pid.ToString()); } catch { }
    }

    /// <summary>停掉上一次运行留下的桥进程。</summary>
    private static void KillStaleBridge(Action<string>? log)
    {
        try
        {
            var f = BridgePidFile();
            if (!File.Exists(f)) { log?.Invoke("[arm] 没有 pid 记录，无法停旧桥"); return; }
            if (!int.TryParse(File.ReadAllText(f).Trim(), out var pid) || pid <= 0) return;
            using var pr = System.Diagnostics.Process.GetProcessById(pid);
            pr.Kill(true);
            pr.WaitForExit(5000);
            log?.Invoke($"[arm] 已停掉旧桥 pid={pid}");
        }
        catch (Exception e) { log?.Invoke("[arm] 停旧桥失败：" + e.Message); }
    }
}
