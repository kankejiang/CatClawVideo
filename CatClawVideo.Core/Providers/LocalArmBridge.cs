using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CatClawVideo.Core.Providers;

/// <summary>
/// 「轻量 ARM 层」本地后端：本机 JRE 跑爬虫桥（bridge.Server --listen），
/// 壳的 ARM native 由随包的 <c>qemu-system-aarch64.exe</c> + mini guest 执行（纯 TCG，
/// 不需要 WSL，也不需要 Android 模拟器）。桌面端像连模拟器里的桥一样连 127.0.0.1:&lt;port&gt;。
///
/// <para>开关（优先级从高到低）：设置页「轻量 ARM 层」偏好 → 环境变量
/// <c>CATCLAW_ARM_BRIDGE=1</c> → 随包运行时齐备时默认开
/// （<see cref="CanDefaultToSystemTransport"/>）。可选覆盖：
/// <c>CATCLAW_ARM_JAVA</c>、<c>CATCLAW_ARM_BRIDGE_JAR</c>、<c>CATCLAW_ARM_QEMU_SYSTEM</c>、
/// <c>CATCLAW_ARM_KERNEL</c>、<c>CATCLAW_ARM_INITRD</c>。</para>
///
/// <para>实测：首页/详情/播放地址链路可用；加密 ext 站点仍受壳的准入限制。
/// 细节见 JavaBridge/armlayer/README.md 与 调查报告-去WSL只用QEMU软模拟-20261112.md。</para>
/// </summary>
public static class LocalArmBridge
{
    private static Process? _proc;
    private static readonly object Gate = new();
    /// <summary>启动串行化：并发调用（首页探测一次就可能触发多个）会各起一个 java，
    /// 只有第一个能绑上端口，其余全 BindException（2026-11-11 实测日志里连刷 4 条）。</summary>
    // StartLock 已由 _starting 取代（2026-11-13）：后者不会让并发调用排队等超时

    /// <summary>界面开关（null = 未设置，回落到环境变量）。</summary>
    public static bool? ForceEnabled;

    /// <summary>桥已通过协议 ping（可以安全 Connect）。启动中为 false。</summary>
    private static volatile bool _ready;

    /// <summary>是否启用了本地 ARM 层后端（界面开关优先，其次环境变量）。</summary>
    public static bool Enabled =>
        ForceEnabled ?? (Environment.GetEnvironmentVariable("CATCLAW_ARM_BRIDGE") is "1" or "true" or "yes");

    /// <summary>
    /// system 传输（Windows 原生 qemu-system-aarch64 + mini guest，免 WSL）的随包三件是否齐备。
    /// <para>这是「默认就走 QEMU 软模拟」的判据：三件齐备才把开关默认打开；
    /// 缺件时保持关闭，行为与以前完全一致（回落模拟器）。</para>
    /// </summary>
    public static bool SystemTransportReady =>
        ResolveRuntimeFile("qemu-system-aarch64.exe", "CATCLAW_ARM_QEMU_SYSTEM") is not null
        && ResolveRuntimeFile("vmlinuz-virt", "CATCLAW_ARM_KERNEL") is not null
        && ResolveRuntimeFile("arm_rpc.cpio.gz", "CATCLAW_ARM_INITRD") is not null
        // qemu-system-aarch64.exe 的 DLL 不在自己目录里；没有 QemuGuest 时
        // 进程会以 0xC0000135 静默退出。把 DLL 目录也纳入“齐备”判据。
        && FindQemuDllDir() is not null;

    /// <summary>JRE + bridge.jar 是否齐备（轻量层跑起来的最小条件）。</summary>
    public static bool RuntimeReady => FindJava() is not null && FindBridgeJar() is not null;

    /// <summary>system 传输 + JRE 都齐备 ⇒ 可以把「轻量 ARM 层」设为默认后端。</summary>
    public static bool CanDefaultToSystemTransport => SystemTransportReady && RuntimeReady;

    /// <summary>启动（或复用）本地桥并等到端口可连接。成功返回 true。</summary>
    public static async Task<bool> TryStartAsync(int port, Action<string>? log = null, CancellationToken ct = default)
    {
        if (!Enabled) return false;
        // ★ 只有「进程活着 **且** 已经 ping 通过」才算可复用。
        //   只看进程活着会骗人：java 刚起来还没监听时，并发调用就返回 true ⇒
        //   EnsureReady 置 _ready 并抢先 Connect() ⇒ 占住桥的唯一 accept 槽 ⇒
        //   真正等待的就绪检测再也 ping 不进来（2026-11-13 实测，白等 90s）。
        lock (Gate) { if (_proc is { HasExited: false } && _ready) return true; }
        // 2026-11-13：正在启动中就**直接放行**，不让后来者排队。
        //   实测：首页探测并发十几个站，每个都进这里；第一个在等 QEMU 起（几十秒），
        //   其余全堵在锁上，25 秒预算一到整层被判不可用 -> 静默回落模拟器
        //   （日志就是十几条 正在准备轻量 ARM 层 然后没了）。
        //   桥是长生命周期资源：等它起好，下一次调用自然命中。
        if (Interlocked.CompareExchange(ref _starting, 1, 0) != 0)
        {
            // ★ 2026-11-13 修正：这里**不能返回 true**（上一版就是因此出问题）。
            //   返回 true 会让 EnsureReady 立刻置 _ready 并 Connect() —— 桥的本地监听
            //   一次只接受一条连接（startLocalListener 串行 accept），那条连接会占住
            //   accept 槽，真正等待中的启动者再也 ping 不进来，白等到 90s 超时。
            //   让并发调用先失败/稍后重试；启动者就绪后写 _ready，其余调用自然命中。
            log?.Invoke("[arm] 本地桥正在启动中，本次请求先跳过（稍后重试）");
            return false;
        }
        try
        {
            return await TryStartCoreAsync(port, log, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _starting, 0);
        }
    }

    /// <summary>1 = 有线程正在启动桥。</summary>
    private static int _starting;

    /// <summary>是否正有一个线程在启动桥（并发调用据此区分「还在起」与「真不可用」）。</summary>
    public static bool IsStarting => Volatile.Read(ref _starting) != 0;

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
                    if (b == mine) { log?.Invoke($"[arm] 127.0.0.1:{port} 已有同版爬虫桥（{b}），直接复用"); _ready = true; return true; }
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
            _ready = true;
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
            // 2026-11-20：FishCrypto.a 是加密 ext 的总开关。新包里它在 <clinit> 被写成常量 false
            //   （iconst_0 → putstatic a），真实赋值藏在 VM 状态机里；不置真则 g() 恒定返回 "{}"，
            //   37 个加密 ext 站点全部装不上（实测：置真后 g() 会真正去调 native 做解密）。
            psi.ArgumentList.Add("-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1," +
                                 "com.github.catvod.spider.FishCrypto#a=1");
            // 2026-11-20：补 FishCrypto#i —— 它是**加密 ext 的总闸**。反编译 InitOrigin.l()：
            //   FishCrypto.i(1, <运行时拼出的字符串>) ; ifne 143  (true=就绪  false=打 boot guard pending)
            //   不加这条，g() 恒定返回 {}，37 个加密 ext 站点全部装不上。
            psi.ArgumentList.Add("-Dcatclaw.gates=com.github.catvod.spider.merge.A.N1#C," +
                                 "com.github.catvod.spider.FishCrypto#businessReady," +
                                 "com.github.catvod.spider.FishCrypto#i," +
                                 "com.github.catvod.spider.FishCrypto#k," +
                                 "com.github.catvod.spider.FishCrypto#l," +
                                 "com.github.catvod.spider.FishCrypto#n," +
                                 "com.github.catvod.spider.merge.A.z1#c");
            // ★ 2026-11-11 修：这三条原来是**开发机绝对路径**（/mnt/d/Code/…），
            //   安装到别的机器上必然不存在 ⇒ 桥起不来 ⇒ 静默回落到模拟器。
            //   现在优先用随包分发的 JavaBridge/armlayer/，找不到才退回旧默认值。
            // ★ 2026-11-13：优先走 **system 传输**（Windows 原生 qemu-system-aarch64 + mini guest），
            //   它不需要 WSL。三件套齐备才启用；缺件时 FishNative 自己会退回 user 传输。
            var sysQemu = ArmRuntimeWin("qemu-system-aarch64.exe",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_QEMU_SYSTEM"), "");
            var sysKernel = ArmRuntimeWin("vmlinuz-virt",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_KERNEL"), "");
            var sysInitrd = ArmRuntimeWin("arm_rpc.cpio.gz",
                Environment.GetEnvironmentVariable("CATCLAW_ARM_INITRD"), "");
            if (sysQemu.Length > 0 && File.Exists(sysQemu)
                && sysKernel.Length > 0 && File.Exists(sysKernel)
                && sysInitrd.Length > 0 && File.Exists(sysInitrd))
            {
                psi.ArgumentList.Add("-Darmlayer.transport=system");
                psi.ArgumentList.Add("-Darmlayer.qemuSystem=" + sysQemu);
                psi.ArgumentList.Add("-Darmlayer.kernel=" + sysKernel);
                psi.ArgumentList.Add("-Darmlayer.initrd=" + sysInitrd);
                psi.ArgumentList.Add("-Darmlayer.console=" + Path.Combine(Path.GetTempPath(), "arm_console.log"));
                // qemu-system 的依赖 DLL 在随包 QemuGuest\ 里（与 x86_64 那个共用一套）
                var dllDir = FindQemuDllDir() ?? "";
                if (dllDir.Length > 0 && Directory.Exists(dllDir))
                    psi.ArgumentList.Add("-Darmlayer.qemuDllDir=" + dllDir);
                else
                    log?.Invoke("[arm] ⚠ 没找到 QemuGuest 目录，qemu-system 可能因缺 DLL 起不来");
                log?.Invoke("[arm] 走 system 传输（qemu-system-aarch64，免 WSL）");
            }
            else
            {
                log?.Invoke($"[arm] system 传输缺件（qemu={File.Exists(sysQemu)} kernel={File.Exists(sysKernel)} " +
                            $"initrd={File.Exists(sysInitrd)}），退回 user 传输（需 WSL）");
            }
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
            var cancelLogged = false;
            while (Environment.TickCount64 < deadline)
            {
                if (await PingAsync(port, CancellationToken.None).ConfigureAwait(false))
                {
                    log?.Invoke($"[arm] 本地爬虫桥就绪：127.0.0.1:{port}");
                    _ready = true;
                    return true;
                }
                if (proc.HasExited) { log?.Invoke($"[arm] 桥进程退出，code={proc.ExitCode}"); _ready = false; return false; }
                try { await Task.Delay(500).ConfigureAwait(false); }
                catch { break; }
                // ★ 2026-11-13：调用方取消时**不再提前返回 false**。
                //   上一轮实测：首页首站 25s 预算先到，TryStart 返回 false ⇒ EnsureReady
                //   判定轻量层不可用 ⇒ 拉起 Android 模拟器；而本地桥 1 秒后其实就绪了，
                //   结果两套后端同时跑。桥是长生命周期资源 —— 等它起好，本次超时由上层预算处理。
                if (ct.IsCancellationRequested && !cancelLogged)
                {
                    cancelLogged = true;
                    log?.Invoke("[arm] 调用方已取消等待，桥继续启动到就绪（不再回落模拟器）");
                }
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
            _ready = false;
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

    /// <summary>
    /// 取随包 ARM 运行时的 **Windows 路径**（system 传输专用，2026-11-13）。
    ///
    /// <p>与 <see cref="ArmRuntime"/> 的区别有两条，都是实测踩出来的：</p>
    /// <ol>
    ///   <li>文件在 <c>JavaBridge\armlayer\runtime\</c> 下，不是 <c>armlayer\</c> 下
    ///       —— 少写一层就是 "system 传输缺件(qemu=False kernel=False initrd=False)"，
    ///       然后静默退回 user 传输去拉模拟器。</li>
    ///   <li>**绝不能转成 WSL 路径**：qemu-system-aarch64.exe 是 Windows 原生程序，
    ///       给它 <c>/mnt/d/...</c> 它找不到文件。</li>
    /// </ol>
    /// </summary>
    private static string ArmRuntimeWin(string name, string? env, string fallbackDev) =>
        ResolveRuntimeFile(name, env) ?? fallbackDev;

    /// <summary>
    /// 供其他本地运行时（如 TvBoxRuntime）复用：找随包的 Windows ARM 运行时文件。
    /// </summary>
    public static string? FindArmRuntimeFile(string name, string? env = null) =>
        ResolveRuntimeFile(name, env);

    /// <summary>
    /// qemu-system-aarch64 的 DLL 目录（QemuGuest）。找法与应用启动路径一致：
    /// 当前程序目录向上 6 级，以及每级的 CatClawVideo 子目录。
    /// </summary>
    public static string? FindQemuDllDir()
    {
        foreach (var root in Candidates())
        {
            var qg = Path.Combine(root, "QemuGuest");
            if (Directory.Exists(qg)) return qg;
            var qg2 = Path.Combine(root, "CatClawVideo.Maui", "QemuGuest");
            if (Directory.Exists(qg2)) return qg2;
        }
        return null;
    }

    /// <summary>环境变量优先，其次随包 `JavaBridge/armlayer/runtime/`；都没有返回 null。</summary>
    private static string? ResolveRuntimeFile(string name, string? env)
    {
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        foreach (var root in Candidates())
        {
            var p = Path.Combine(root, "JavaBridge", "armlayer", "runtime", name);
            if (File.Exists(p) || Directory.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>给别的模块复用：找随包的 JavaBridge 目录（注入门面类要用）。</summary>
    public static string? FindJavaBridgeDirForTools() => FindJavaBridgeDir();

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
