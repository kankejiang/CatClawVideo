using CatClaw.Qemu;

// ART 桥守护进程：起 QEMU x86_64 ART guest（真 ART + ARM64 binfmt 转译），
// 把 guest 内 bridge.Server 的端口号打给父进程（stdout 第一行 PORT=<n>），然后守着 VM。
// 父进程（CatClawVideo.exe）直连该端口，说同一套 bridge JSON 协议。
QemuPaths.FolderName = "CatClawVideo";
Console.OutputEncoding = System.Text.Encoding.UTF8;

var runtimeDir = Environment.GetEnvironmentVariable("ART_RUNTIME_DIR") is { Length: > 0 } d
    ? d
    : @"D:\Code\CatClawVideo\QemuGuest";
var memMb = int.TryParse(Environment.GetEnvironmentVariable("ART_MEM_MB"), out var m) ? m : 8192;

void Log(string s) => Console.Error.WriteLine(s);

var guest = new QemuArtGuest(runtimeDir, Log)
{
    GuestArch = GuestArch.X86_64,
    KernelFileName = Path.Combine("x86guest", "vmlinuz-6.1.0-50-amd64"),
    GuestInitrdName = Path.Combine("x86guest", "art_initrd_x64.gz"),
    GuestQemuExeName = "qemu-system-x86_64.exe",
    GuestMemoryOverrideMb = memMb,
};

try
{
    var conn = await guest.ConnectAsync();
    if (conn is null)
    {
        Log("[art] 桥未就绪，退出");
        return 3;
    }
    var (w, r) = conn.Value;
    try { w.Dispose(); r.Dispose(); } catch { /* 让出单客户端端口给父进程 */ }

    Console.WriteLine($"PORT={guest.BridgePort}");
    // 爬虫回的播放地址写的是它自己 /proxy 的 guest 回环端口（9978），
    // 宿主必须换成 hostfwd 隧道端口才连得上。没有隧道就报 0，父进程按原样用。
    Console.WriteLine($"TUNNELS=proxy={guest.ProxyTunnelPort};goproxy={guest.GoProxyTunnelPort}");
    Console.Out.Flush();
    Log($"[art] ready port={guest.BridgePort} mem={memMb}MB");

    // 父进程退出/关闭 stdin 即停 VM
    var stdin = Console.In;
    _ = Task.Run(async () =>
    {
        try { await stdin.ReadLineAsync(); } catch { }
        try { guest.Dispose(); } catch { }
        Environment.Exit(0);
    });
    await Task.Delay(Timeout.Infinite);
    return 0;
}
catch (Exception ex)
{
    Log("[art] 启动失败: " + ex);
    try { guest.Dispose(); } catch { }
    return 4;
}
