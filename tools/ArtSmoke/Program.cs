using CatClaw.Qemu;

QemuPaths.FolderName = "CatClawVideo";
Console.OutputEncoding = System.Text.Encoding.UTF8;

var mem = Environment.GetEnvironmentVariable("ART_MEM_MB") is { Length: > 0 } s && int.TryParse(s, out var m) ? m : 8192;
var stopFile = @"C:\Users\lvjin\AppData\Local\CatClawVideo\artsmoke.stop";
try { File.Delete(stopFile); } catch { }

Console.WriteLine($"[smoke] GuestMemoryOverrideMb={mem}");

var guest = new QemuArtGuest(@"D:\Code\CatClawVideo\QemuGuest", m => Console.WriteLine(m))
{
    GuestArch = GuestArch.X86_64,
    KernelFileName = Path.Combine("x86guest", "vmlinuz-6.1.0-50-amd64"),
    GuestInitrdName = Path.Combine("x86guest", "art_initrd_x64.gz"),
    GuestQemuExeName = "qemu-system-x86_64.exe",
    GuestMemoryOverrideMb = mem,
};

var started = DateTime.Now;
var conn = await guest.ConnectAsync();
Console.WriteLine($"[smoke] connect={(conn is null ? "null" : "ok")} in {(DateTime.Now - started).TotalSeconds:F1}s port={guest.BridgePort}");
if (conn is null)
{
    guest.Dispose();
    return 2;
}

var (w, r) = conn.Value;
// guest 的 bridge Server 是单客户端 accept 循环：这里握一下就走，把端口让给外部探针。
try { w.Dispose(); r.Dispose(); } catch { }

Console.WriteLine($"[smoke] READY port={guest.BridgePort} 等待 {stopFile}");
var deadline = DateTime.UtcNow.AddMinutes(40);
while (DateTime.UtcNow < deadline && !File.Exists(stopFile))
    await Task.Delay(1000);

Console.WriteLine("[smoke] 退出");
guest.Dispose();
return 0;
