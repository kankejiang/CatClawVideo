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

        var java = Environment.GetEnvironmentVariable("CATCLAW_ARM_JAVA") ?? FindJava();
        var jar = Environment.GetEnvironmentVariable("CATCLAW_ARM_BRIDGE_JAR") ?? FindBridgeJar();
        if (java is null || jar is null)
        {
            log?.Invoke("[arm] 找不到 java 或 bridge.jar，回落到模拟器方案");
            return false;
        }

        // 只有真的回了 pong 才算「已有桥」——端口被 adb forward 占着时也能 connect，
        // 但那是模拟器的转发，不是我们的本地桥（实测踩过：18700 被 adb 占着）。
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

            for (var i = 0; i < 180; i++)
            {
                if (await PingAsync(port, ct).ConfigureAwait(false))
                {
                    log?.Invoke($"[arm] 本地爬虫桥就绪：127.0.0.1:{port}");
                    return true;
                }
                if (proc.HasExited) { log?.Invoke($"[arm] 桥进程退出，code={proc.ExitCode}"); return false; }
                await Task.Delay(500, ct).ConfigureAwait(false);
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
}
