//! CatClaw ART host（Rust 后端原型）
//!
//! 目标：把「Windows 宿主 → x86_64 Android 13 ART guest（libndk_translation 原生桥）」
//! 这条通路做成 Rust 可复用后端：
//!
//!   1. 拉起 QEMU（WHPX）跑 `QemuGuest/x86guest` 的 ART mini guest；
//!   2. 起一条 UDP DNS 转发（guest 没有 netd，bionic 的域名解析要宿主代劳）；
//!   3. 经 slirp hostfwd 连 guest 内 `bridge.Server`，说与桌面桥完全一致的行协议；
//!   4. `guard` 模式：raw guard jar 写进 guest → load（ART 里 System.load 走
//!      libndk_translation 转译 ARM64 so）→ 调 homeContent，验证原生桥端到端可用。
//!
//! 用法：
//!   catclaw-art-host ping
//!   catclaw-art-host --attach 127.0.0.1:18600 ping      # 附着到已在跑的 guest
//!   catclaw-art-host guard --jar <raw-jar> --class YGPGuard [--site rustprobe]
//!                        [--ext <json>] [--method homeContent] [--args '[""]']
//!
//! 退出码：0 = 全部步骤 ok；1 = 参数/环境错误；2 = 某一步桥调用失败。

mod base64;
mod dns;
mod jsonlite;
mod qemu;
mod rpc;

use qemu::{LaunchCfg, Qemu};
use rpc::Bridge;
use std::io::Write;
use std::net::{SocketAddr, TcpListener};
use std::path::PathBuf;
use std::time::{Duration, Instant};

const BRIDGE_SEED: u16 = 19_600;

// ─────────────────────────── 参数 ───────────────────────────

struct Opts {
    runtime_dir: Option<PathBuf>,
    attach: Option<String>,
    kernel: Option<String>,
    initrd: Option<String>,
    data_image: Option<PathBuf>,
    mem_mb: u32,
    smp: u32,
    accel: String,
    timeout_secs: u64,
    keep: bool,
    verbose: bool,
    gpu: bool,
    no_dns: bool,
    bridges: u32,
}

impl Default for Opts {
    fn default() -> Self {
        Self {
            runtime_dir: None,
            attach: None,
            kernel: None,
            initrd: None,
            data_image: None,
            mem_mb: std::env::var("ART_MEM_MB")
                .ok()
                .and_then(|v| v.trim().parse().ok())
                .unwrap_or(6144),
            smp: 4,
            accel: "whpx".into(),
            timeout_secs: 300,
            keep: false,
            verbose: std::env::var("CATCLAW_ART_VERBOSE")
                .map(|v| v.trim() == "1" || v.eq_ignore_ascii_case("true"))
                .unwrap_or(false),
            gpu: false,
            no_dns: false,
            bridges: std::env::var("CATCLAW_BRIDGES")
                .ok()
                .and_then(|v| v.trim().parse::<u32>().ok())
                .filter(|n| (2..=8).contains(n))
                .unwrap_or(1),
        }
    }
}

struct GuardArgs {
    jar: PathBuf,
    class: String,
    site: String,
    ext: Option<String>,
    method: String,
    args: String,
    no_write: bool,
}

enum Cmd {
    Ping,
    Serve,
    Guard(GuardArgs),
}

fn usage() -> &'static str {
    "CatClaw ART host（Rust 原型）

用法：
  catclaw-art-host [全局选项] ping
  catclaw-art-host [全局选项] serve        # 对齐 ArtBridgeHost：stdout 打 PORT=/TUNNELS=，stdin EOF 收 VM
  catclaw-art-host [全局选项] guard --jar <raw-jar> --class <类名> [guard 选项]

全局选项：
  --runtime-dir <目录>    QemuGuest 运行时目录（默认 $CATCLAW_RUNTIME_DIR 或 ./QemuGuest）
  --kernel <路径>         guest 内核（默认 x86guest/vmlinuz-6.1.0-50-amd64）
  --initrd <路径>         guest initrd（默认 x86guest/art_initrd_x64.gz；用于瘦身候选回归）
  --data-image <路径>     挂持久数据盘（ext4 镜像，app 的 art-guest-data.img；/data 跨重启保留）
  --attach <host:port>    不自起 VM，直接连已在跑的 guest 桥（如 127.0.0.1:18600）
  --mem <MB>              guest 内存（默认 6144）
  --smp <N>               vCPU 数（默认 4）
  --accel <whpx|tcg>      加速器（默认 whpx；无硬件虚拟化时用 tcg 会很慢）
  --timeout <秒>          等 guest 桥就绪的上限（默认 300）
  --bridges <N>           同 VM 内并排桥数量（默认 1）
  --dns-upstream <列表>   逗号分隔的上游 DNS（默认 223.5.5.5:53,8.8.8.8:53）
  --no-dns                不起 DNS 转发（guest 只能解析不了域名）
  --gpu                   挂 virtio-gpu（默认无头）
  --verbose               打进全部 QEMU/guest 串口日志
  --keep                  跑完不停 VM，按 Enter 结束

guard 选项：
  --jar <路径>            raw guard jar（含 assets/*.guard 的那份）
  --class <类名>          TVBox 站点类名（csp_ 前缀后的部分，如 YGPGuard）
  --site <key>            站点 key（默认 rustprobe）
  --ext <JSON 或字符串>   站点 ext（原样 JSON 或普通字符串；默认空串）
  --method <方法名>       load 后调用的方法（默认 homeContent）
  --args <JSON 数组>      方法参数（默认 [\"\"]）
  --no-write              跳过 writefile（假设 guest 里已有该 jar）
"
}

fn parse_args() -> Result<(Opts, Cmd), String> {
    let mut opts = Opts::default();
    let mut cmd: Option<Cmd> = None;
    let mut saw_guard = false;
    let mut guard_jar: Option<PathBuf> = None;
    let mut guard_class: Option<String> = None;
    let mut guard_site = "rustprobe".to_string();
    let mut guard_ext: Option<String> = None;
    let mut guard_method = "homeContent".to_string();
    let mut guard_args = "[\"\"]".to_string();
    let mut guard_no_write = false;

    let mut it = std::env::args().skip(1).peekable();
    while let Some(arg) = it.next() {
        match arg.as_str() {
            "-h" | "--help" => {
                print!("{}", usage());
                std::process::exit(0);
            }
            "ping" if cmd.is_none() => cmd = Some(Cmd::Ping),
            "serve" if cmd.is_none() => cmd = Some(Cmd::Serve),
            "guard" if cmd.is_none() => saw_guard = true,
            "--runtime-dir" => {
                opts.runtime_dir = Some(PathBuf::from(need_value(&mut it, &arg)?));
            }
            "--attach" => opts.attach = Some(need_value(&mut it, &arg)?),
            "--kernel" => opts.kernel = Some(need_value(&mut it, &arg)?),
            "--initrd" => opts.initrd = Some(need_value(&mut it, &arg)?),
            "--data-image" => {
                opts.data_image = Some(PathBuf::from(need_value(&mut it, &arg)?))
            }
            "--mem" => {
                opts.mem_mb = need_value(&mut it, &arg)?
                    .parse()
                    .map_err(|_| "--mem 需要整数".to_string())?
            }
            "--smp" => {
                opts.smp = need_value(&mut it, &arg)?
                    .parse()
                    .map_err(|_| "--smp 需要整数".to_string())?
            }
            "--accel" => opts.accel = need_value(&mut it, &arg)?,
            "--timeout" => {
                opts.timeout_secs = need_value(&mut it, &arg)?
                    .parse()
                    .map_err(|_| "--timeout 需要整数秒".to_string())?
            }
            "--bridges" => {
                opts.bridges = need_value(&mut it, &arg)?
                    .parse()
                    .map_err(|_| "--bridges 需要整数".to_string())?
            }
            "--dns-upstream" => {
                let _ = need_value(&mut it, &arg)?; // 兼容旧参数：宿主 resolver 已接管，无需上游地址
            }
            "--no-dns" => opts.no_dns = true,
            "--gpu" => opts.gpu = true,
            "--verbose" => opts.verbose = true,
            "--keep" => opts.keep = true,
            "--jar" => guard_jar = Some(PathBuf::from(need_value(&mut it, &arg)?)),
            "--class" => guard_class = Some(need_value(&mut it, &arg)?),
            "--site" => guard_site = need_value(&mut it, &arg)?,
            "--ext" => guard_ext = Some(need_value(&mut it, &arg)?),
            "--method" => guard_method = need_value(&mut it, &arg)?,
            "--args" => guard_args = need_value(&mut it, &arg)?,
            "--no-write" => guard_no_write = true,
            other => return Err(format!("不认识的参数：{other}\n\n{}", usage())),
        }
    }

    if !matches!(opts.accel.as_str(), "whpx" | "tcg") {
        return Err("--accel 只支持 whpx / tcg".into());
    }
    if opts.bridges == 0 || opts.bridges > 8 {
        return Err("--bridges 取 1..8".into());
    }

    // 有 guard 专属参数但没写 guard 命令时，默认按 guard 处理（方便直接传 --jar）。
    let is_guard = saw_guard || guard_jar.is_some() || guard_class.is_some();
    if is_guard {
        let jar = guard_jar.ok_or("guard 模式缺 --jar")?;
        let class = guard_class.ok_or("guard 模式缺 --class")?;
        if !jar.is_file() {
            return Err(format!("--jar 不存在：{}", jar.display()));
        }
        cmd = Some(Cmd::Guard(GuardArgs {
            jar,
            class,
            site: guard_site,
            ext: guard_ext,
            method: guard_method,
            args: guard_args,
            no_write: guard_no_write,
        }));
    }
    // 无子命令时：带 --attach 视为 ping，否则默认 serve（drop-in .NET ArtBridgeHost 的用法）。
    let default_cmd = if opts.attach.is_some() {
        Cmd::Ping
    } else {
        Cmd::Serve
    };
    Ok((opts, cmd.unwrap_or(default_cmd)))
}

fn need_value(
    it: &mut std::iter::Peekable<std::iter::Skip<std::env::Args>>,
    flag: &str,
) -> Result<String, String> {
    it.next().ok_or_else(|| format!("{flag} 缺参数值"))
}

// ─────────────────────────── 环境/端口 ───────────────────────────

fn find_runtime(explicit: Option<PathBuf>) -> Result<PathBuf, String> {
    let mut candidates: Vec<PathBuf> = Vec::new();
    if let Some(p) = explicit {
        candidates.push(p);
    } else {
        // 产品宿主（.NET QemuArtGuest / ArtBridgeHost）用的环境变量名
        if let Ok(dir) = std::env::var("ART_RUNTIME_DIR") {
            if !dir.trim().is_empty() {
                candidates.push(PathBuf::from(dir));
            }
        }
        if let Ok(dir) = std::env::var("CATCLAW_RUNTIME_DIR") {
            if !dir.trim().is_empty() {
                candidates.push(PathBuf::from(dir));
            }
        }
        if let Ok(cwd) = std::env::current_dir() {
            candidates.push(cwd.join("QemuGuest"));
            if let Some(parent) = cwd.parent() {
                candidates.push(parent.join("QemuGuest"));
            }
        }
        candidates.push(PathBuf::from(r"D:\Code\CatClawVideo\QemuGuest"));
    }
    for dir in candidates {
        let ok = dir.join("qemu-system-x86_64.exe").is_file()
            && dir.join("x86guest/art_initrd_x64.gz").is_file();
        if ok {
            return Ok(dir);
        }
    }
    Err("找不到 QemuGuest 运行时（需要 qemu-system-x86_64.exe + x86guest/art_initrd_x64.gz）；用 --runtime-dir 指定".into())
}

/// 默认持久盘：与 .NET 宿主一致（`%LOCALAPPDATA%\CatClawVideo\art-guest-data.img`；
/// `CATCLAW_ART_DATA=0` 可关闭）。
fn default_data_image() -> Option<PathBuf> {
    if std::env::var("CATCLAW_ART_DATA")
        .map(|v| v == "0")
        .unwrap_or(false)
    {
        return None;
    }
    let base = std::env::var_os("LOCALAPPDATA")?;
    let path = PathBuf::from(base)
        .join("CatClawVideo")
        .join("art-guest-data.img");
    if path.is_file() {
        return Some(path);
    }
    // 发布版首次启动：自动建 16GB 稀疏持久盘（登录态跨重启）；失败就无持久盘继续。
    if let Some(parent) = path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    match qemu::create_sparse_image(&path, 16 * 1024 * 1024 * 1024) {
        Ok(()) => {
            eprintln!("[art-host] 已创建持久盘（16GB 稀疏）：{}", path.display());
            Some(path)
        }
        Err(e) => {
            eprintln!("[art-host] 持久盘创建失败（本次无持久盘）：{e}");
            None
        }
    }
}

/// JSON 字符串转义（prefsput 的 xml 内容含引号/换行/反斜杠）。
fn json_escape(s: &str) -> String {
    let mut out = String::with_capacity(s.len() + 32);
    for c in s.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out
}

/// 把宿主持久化的 shared_prefs（网盘 Cookie/登录态）回灌到 guest。
/// 必须在任何 spider 代码之前调用（guest 的 /data 是 tmpfs，冷启即清）。
fn inject_host_prefs(bridge: &mut Bridge) -> usize {
    let Some(base) = std::env::var_os("LOCALAPPDATA") else {
        return 0;
    };
    let dir = PathBuf::from(base)
        .join("CatClawVideo")
        .join("tvbox")
        .join("shared_prefs");
    let Ok(entries) = std::fs::read_dir(&dir) else {
        return 0;
    };
    let mut done = 0usize;
    for (idx, entry) in entries.flatten().enumerate() {
        let path = entry.path();
        if path.extension().and_then(|e| e.to_str()) != Some("xml") {
            continue;
        }
        let Ok(xml) = std::fs::read_to_string(&path) else {
            continue;
        };
        let stem = path
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("default");
        let body = format!(
            "\"op\":\"prefsput\",\"name\":\"{}\",\"xml\":\"{}\"",
            json_escape(stem),
            json_escape(&xml)
        );
        match bridge.call(9000 + idx as u64, &body, Duration::from_secs(10)) {
            Ok(line) if jsonlite::is_ok(&line) => done += 1,
            Ok(line) => eprintln!(
                "[art-host] prefs 回灌 {} 失败：{}",
                stem,
                line.trim()
            ),
            Err(e) => eprintln!("[art-host] prefs 回灌 {} 异常：{e}", stem),
        }
    }
    done
}

fn pick_tcp(seed: u16) -> u16 {    for port in seed..seed.saturating_add(400) {
        if TcpListener::bind(("127.0.0.1", port)).is_ok() {
            return port;
        }
    }
    TcpListener::bind(("127.0.0.1", 0))
        .and_then(|l| l.local_addr())
        .map(|a| a.port())
        .unwrap_or(seed)
}

// ─────────────────────────── 主流程 ───────────────────────────

fn main() {
    if let Err(e) = std::io::stdout().flush() {
        eprintln!("[art-host] stdout flush 失败：{e}");
    }
    match run() {
        Ok(code) => std::process::exit(code),
        Err(e) => {
            eprintln!("[art-host] 错误：{e}");
            std::process::exit(1);
        }
    }
}

fn run() -> Result<i32, String> {
    let (opts, cmd) = parse_args()?;

    // ── 附着模式：不自起 VM，直接连已在跑的 guest 桥 ──
    if let Some(attach) = &opts.attach {
        if matches!(cmd, Cmd::Serve) {
            return Err("serve 模式不能配合 --attach".into());
        }
        let addr: SocketAddr = attach
            .parse()
            .map_err(|_| format!("--attach 需要 host:port，实际是 {attach}"))?;
        eprintln!("[art-host] 附着已有 guest 桥 {addr}（不自起 VM）");
        let mut bridge = wait_attach(addr, opts.timeout_secs)?;
        return run_ops(&mut bridge, &cmd);
    }

    // ── 自起 VM ──
    let runtime = find_runtime(opts.runtime_dir.clone())?;
    eprintln!("[art-host] runtime = {}", runtime.display());

    let bridge_port = pick_tcp(BRIDGE_SEED);
    let media_port = pick_tcp(bridge_port.saturating_add(1));
    let proxy_port = pick_tcp(media_port.saturating_add(1));
    let goproxy_port = pick_tcp(proxy_port.saturating_add(1));
    let dns_port = if opts.no_dns {
        0
    } else {
        dns::spawn().map_err(|e| format!("起 DNS 代答失败：{e}"))?
    };

    // 持久盘默认对齐 .NET 宿主：CATCLAW_ART_DATA!=0 且 %LOCALAPPDATA%\CatClawVideo\art-guest-data.img
    // 存在时自动挂上（登录态跨重启）；--data-image 显式指定优先。
    let data_image = opts.data_image.clone().or_else(default_data_image);
    if let Some(img) = &data_image {
        eprintln!("[art-host] 持久盘：{}", img.display());
    }

    // 多桥：guest /init 起 N 个桥，guest 端口 = bridge_port..+N-1；
    // 副桥宿主端口逐个探测（不能直接用 bridge_port+k，可能被 media/adb 占用）。
    let bridges = opts.bridges;
    let mut side_bridges: Vec<(u16, u16)> = Vec::new();
    for k in 1..bridges {
        let guest = bridge_port.saturating_add(k as u16);
        let host = pick_tcp(bridge_port.saturating_add(40 + k as u16 * 4));
        side_bridges.push((host, guest));
    }
    // adb 隧道（排障用，对齐 .NET 的 hostfwd→guest 5555）；CATCLAW_ART_ADB=0 关闭。
    let adb_port = if std::env::var("CATCLAW_ART_ADB")
        .map(|v| v == "0")
        .unwrap_or(false)
    {
        0
    } else {
        pick_tcp(bridge_port.saturating_add(30))
    };
    if bridges > 1 {
        eprintln!(
            "[art-host] 多桥：{bridges} 个；副桥宿主端口 {:?}",
            side_bridges.iter().map(|(h, _)| *h).collect::<Vec<_>>()
        );
    }
    if adb_port > 0 {
        eprintln!("[art-host] adb 隧道：127.0.0.1:{adb_port} → guest 5555");
    }

    // 握手行要在 cfg 拿走 side_bridges 之后还能用，先留一份。
    let side_for_handshake = side_bridges.clone();

    let mut cfg = LaunchCfg {
        runtime_dir: runtime,
        kernel: opts
            .kernel
            .clone()
            .unwrap_or_else(|| "x86guest/vmlinuz-6.1.0-50-amd64".to_string()),
        initrd: opts
            .initrd
            .clone()
            .unwrap_or_else(|| "x86guest/art_initrd_x64.gz".to_string()),
        data_image,
        mem_mb: opts.mem_mb,
        smp: opts.smp,
        accel: opts.accel.clone(),
        gpu: opts.gpu,
        bridge_port,
        media_port,
        proxy_port,
        goproxy_port,
        adb_port,
        side_bridges,
        dns_port,
        bridges,
        verbose: opts.verbose,
    };
    let mut vm = match Qemu::start(&cfg) {
        Ok(v) => v,
        Err(err) if cfg.data_image.is_some() => {
            // 持久盘被其它进程/杀软短暂占用时，QEMU 会直接以「拒绝访问」退出。
            // 不能因此让整个虚拟机方案不可用：先降级到临时 /data 启动，并把原因留给日志。
            eprintln!("[art-host] 持久盘启动失败，降级为临时 /data：{err}");
            cfg.data_image = None;
            Qemu::start(&cfg)?
        }
        Err(err) => return Err(err),
    };
    eprintln!(
        "[art-host] 宿主端口：bridge={bridge_port} proxy={proxy_port} goproxy={goproxy_port} dns={dns_port} adb={adb_port}"
    );

    let addr = SocketAddr::from(([127, 0, 0, 1], bridge_port));
    let started = Instant::now();
    let mut bridge = match wait_ready(&mut vm, addr, Duration::from_secs(opts.timeout_secs)) {
        Ok(v) => v,
        Err(err) if cfg.data_image.is_some() => {
            // QEMU 往往已经成功 spawn，真正打开持久盘失败发生在 guest 启动阶段。
            // 这种错误不能让整个虚拟机方案失败：重试一次临时 /data。
            eprintln!("[art-host] 持久盘运行期失败，降级为临时 /data 重启：{err}");
            vm.shutdown();
            cfg.data_image = None;
            vm = Qemu::start(&cfg)?;
            wait_ready(&mut vm, addr, Duration::from_secs(opts.timeout_secs))?
        }
        Err(err) => return Err(err),
    };
    eprintln!(
        "[art-host] guest 桥就绪，用时 {:.1}s",
        started.elapsed().as_secs_f64()
    );

    let code = if matches!(cmd, Cmd::Serve) {
        // guest 的 /data 是 tmpfs：宿主持久化的 shared_prefs（网盘 Cookie/登录态）
        // 必须在任何 spider 代码跑之前回灌，否则每次冷启都要重新扫码。
        let injected = inject_host_prefs(&mut bridge);
        eprintln!("[art-host] 已回灌宿主 prefs：{injected} 个");
        drop(bridge);
        serve_handshake(bridge_port, proxy_port, goproxy_port, &side_for_handshake)?;
        let alive = serve_wait(&mut vm);
        vm.shutdown();
        match alive {
            Ok(()) => 0,
            Err(e) => {
                eprintln!("[art-host] serve：{e}");
                2
            }
        }
    } else {
        let code = run_ops(&mut bridge, &cmd)?;
        if opts.keep {
            eprintln!("[art-host] --keep：VM 保持运行，按 Enter 结束并关闭 guest");
            let mut line = String::new();
            let _ = std::io::stdin().read_line(&mut line);
        }
        drop(bridge);
        vm.shutdown();
        code
    };
    Ok(code)
}

/// `serve` 模式：输出与 .NET `ArtBridgeHost` 相同的握手行，然后等 stdin EOF 再收 VM。
///
/// 父进程（CatClawVideo）读第一行 `PORT=`、第二行 `TUNNELS=` 后直连 guest 桥；
/// 父进程退出/关闭 stdin ⇒ 这里收尾，避免留下孤儿 QEMU。
fn serve_handshake(
    bridge_port: u16,
    proxy_port: u16,
    goproxy_port: u16,
    side_bridges: &[(u16, u16)],
) -> Result<(), String> {
    use std::io::Write;
    let stdout = std::io::stdout();
    let mut out = stdout.lock();
    writeln!(out, "PORT={bridge_port}").map_err(|e| format!("写 PORT 失败：{e}"))?;
    writeln!(
        out,
        "TUNNELS=proxy={proxy_port};goproxy={goproxy_port}"
    )
    .map_err(|e| format!("写 TUNNELS 失败：{e}"))?;
    // 副桥（多桥并行）：宿主侧端口，逗号分隔，空表示单桥。
    // 父进程按站点哈希把 load/call 分散到这些通道，避免所有站点串行排队。
    let side = side_bridges
        .iter()
        .map(|(host, _)| host.to_string())
        .collect::<Vec<_>>()
        .join(",");
    writeln!(out, "SIDEBRIDGES={side}").map_err(|e| format!("写 SIDEBRIDGES 失败：{e}"))?;
    out.flush().map_err(|e| format!("flush stdout 失败：{e}"))?;
    drop(out);
    eprintln!("[art-host] serve：PORT/TUNNELS/SIDEBRIDGES 已输出，等 stdin 关闭…");
    Ok(())
}

/// `serve` 常驻：stdin 关闭 ⇒ 正常收尾；QEMU 意外退出 ⇒ 返回错误（让父进程重启）。
fn serve_wait(vm: &mut Qemu) -> Result<(), String> {
    use std::sync::mpsc::{channel, TryRecvError};
    let (tx, rx) = channel::<()>();
    std::thread::Builder::new()
        .name("art-stdin".into())
        .spawn(move || {
            let mut line = String::new();
            loop {
                match std::io::stdin().read_line(&mut line) {
                    Ok(0) => break,
                    Ok(_) => line.clear(),
                    Err(_) => break,
                }
            }
            let _ = tx.send(());
        })
        .map_err(|e| format!("起 stdin 线程失败：{e}"))?;

    loop {
        match vm.try_wait() {
            Ok(Some(status)) => return Err(format!("QEMU 意外退出：{status}")),
            Ok(None) => {}
            Err(e) => return Err(format!("查询 QEMU 状态失败：{e}")),
        }
        match rx.try_recv() {
            Ok(()) | Err(TryRecvError::Disconnected) => break,
            Err(TryRecvError::Empty) => {}
        }
        std::thread::sleep(std::time::Duration::from_millis(500));
    }
    eprintln!("[art-host] serve：stdin 已关闭，正在回收 VM");
    Ok(())
}

fn wait_ready(vm: &mut Qemu, addr: SocketAddr, timeout: Duration) -> Result<Bridge, String> {
    let deadline = Instant::now() + timeout;
    loop {
        match vm.try_wait() {
            Ok(Some(status)) => {
                let tail = vm.tail(30).join("\n");
                return Err(format!("QEMU 提前退出（{status}）：\n{tail}"));
            }
            Ok(None) => {}
            Err(e) => return Err(format!("查询 QEMU 状态失败：{e}")),
        }
        // 轮询粒度：以前是 1.5s + ping 读超时 4s。实测 guest 在 6.4~6.8s 就开始监听，
        // 但宿主固定 7.5s 才发现（要么卡在 4s 读超时，要么被 1.5s 的对齐点拖住）。
        // 改成 250ms 一探、ping 只等 800ms：桥一就绪就能立刻接上，冷启省约 0.7~1s。
        if let Ok(mut b) = Bridge::connect(addr, Duration::from_millis(500)) {
            if b.ping_timeout(Duration::from_millis(800)) {
                return Ok(b);
            }
        }
        if Instant::now() >= deadline {
            let tail = vm.tail(30).join("\n");
            return Err(format!("等 guest 桥超时（{timeout:?}）：\n{tail}"));
        }
        std::thread::sleep(Duration::from_millis(250));
    }
}

fn wait_attach(addr: SocketAddr, timeout_secs: u64) -> Result<Bridge, String> {
    let deadline = Instant::now() + Duration::from_secs(timeout_secs);
    loop {
        if let Ok(mut b) = Bridge::connect(addr, Duration::from_millis(500)) {
            if b.ping_timeout(Duration::from_millis(800)) {
                return Ok(b);
            }
        }
        if Instant::now() >= deadline {
            return Err(format!("连不上 guest 桥 {addr}（{timeout_secs}s 超时）"));
        }
        std::thread::sleep(Duration::from_millis(250));
    }
}

// ─────────────────────────── 桥操作 ───────────────────────────

fn do_op(
    bridge: &mut Bridge,
    next_id: &mut u64,
    label: &str,
    body: &str,
    timeout: Duration,
) -> (bool, String) {
    let id = *next_id;
    *next_id += 1;
    let start = Instant::now();
    match bridge.call(id, body, timeout) {
        Ok(line) => {
            let ok = jsonlite::is_ok(&line);
            println!(
                "[art-host] {label} ok={ok} elapsed={:.1}ms",
                start.elapsed().as_secs_f64() * 1000.0
            );
            if !ok {
                eprintln!("[art-host] {label} 应答：{}", jsonlite::snippet(&line, 600));
            }
            (ok, line)
        }
        Err(e) => {
            println!(
                "[art-host] {label} 失败 elapsed={:.1}ms",
                start.elapsed().as_secs_f64() * 1000.0
            );
            eprintln!("[art-host] {label} 错误：{e}");
            (false, String::new())
        }
    }
}

fn run_ops(bridge: &mut Bridge, cmd: &Cmd) -> Result<i32, String> {
    let mut id: u64 = 1;
    let mut failures = 0u32;

    match cmd {
        Cmd::Serve => { /* serve 模式在上层直接处理，不进入 run_ops */ }
        Cmd::Ping => {
            let (ok, _) = do_op(
                bridge,
                &mut id,
                "ping",
                "\"op\":\"ping\"",
                Duration::from_secs(10),
            );
            if !ok {
                failures += 1;
            }
        }
        Cmd::Guard(g) => {
            let jar = std::fs::read(&g.jar)
                .map_err(|e| format!("读 jar 失败 {}：{e}", g.jar.display()))?;
            let guest_path = format!("/data/cache/sharedb/rust-{:016x}.jar", fnv1a(&jar));
            eprintln!(
                "[art-host] guard jar {}（{} KB）→ guest {}",
                g.jar.display(),
                jar.len() / 1024,
                guest_path
            );

            if !g.no_write {
                let b64 = base64::encode(&jar);
                eprintln!("[art-host] writefile base64 {} KB", b64.len() / 1024);
                let body = format!(
                    "\"op\":\"writefile\",\"path\":\"{}\",\"data\":\"{}\"",
                    jsonlite::escape(&guest_path),
                    b64
                );
                let (ok, _) = do_op(
                    bridge,
                    &mut id,
                    "writefile",
                    &body,
                    Duration::from_secs(300),
                );
                if !ok {
                    failures += 1;
                    println!("SUMMARY failures={failures}");
                    return Ok(2);
                }
            }

            let ext_value = match &g.ext {
                Some(raw) => {
                    let trimmed = raw.trim_start();
                    if trimmed.starts_with('{')
                        || trimmed.starts_with('[')
                        || trimmed.starts_with('"')
                    {
                        raw.clone()
                    } else {
                        format!("\"{}\"", jsonlite::escape(raw))
                    }
                }
                None => "\"\"".to_string(),
            };
            let body = format!(
                "\"op\":\"load\",\"site\":\"{}\",\"className\":\"{}\",\"ext\":{},\"jars\":[\"{}\"],\"rawJar\":\"{}\"",
                jsonlite::escape(&g.site),
                jsonlite::escape(&g.class),
                ext_value,
                jsonlite::escape(&guest_path),
                jsonlite::escape(&guest_path)
            );
            let (load_ok, load_line) =
                do_op(bridge, &mut id, "load", &body, Duration::from_secs(300));
            if !load_ok {
                failures += 1;
                eprintln!("[art-host] load 应答：{}", jsonlite::snippet(&load_line, 800));
                println!("SUMMARY failures={failures}");
                return Ok(2);
            }

            let args = if g.args.trim().is_empty() {
                "[\"\"]".to_string()
            } else {
                g.args.clone()
            };
            let body = format!(
                "\"op\":\"call\",\"site\":\"{}\",\"method\":\"{}\",\"args\":{}",
                jsonlite::escape(&g.site),
                jsonlite::escape(&g.method),
                args
            );
            let (call_ok, call_line) =
                do_op(bridge, &mut id, "call", &body, Duration::from_secs(300));
            if call_ok {
                println!("[art-host] result: {}", jsonlite::snippet(&call_line, 1200));
            } else {
                failures += 1;
            }
        }
    }

    println!("SUMMARY failures={failures}");
    Ok(if failures == 0 { 0 } else { 2 })
}

fn fnv1a(data: &[u8]) -> u64 {
    let mut hash: u64 = 0xcbf2_9ce4_8422_2325;
    for &b in data {
        hash ^= b as u64;
        hash = hash.wrapping_mul(0x0000_0100_0000_01b3);
    }
    hash
}
