//! QEMU x86_64 guest 生命周期（Rust 侧）。
//!
//! 与 C# 套件（`CatClaw.Qemu.QemuHostRuntime`）保持**同一套启动参数**：
//! Android 13 ART rootfs + libndk_translation 的 x86 mini guest，
//! 桥端口经 slirp hostfwd 映射到宿主回环。
//!
//! 当前只保留原型必需项：单桥、无持久盘、无 GPU（`--gpu` 可开）。

use std::collections::VecDeque;
use std::io::{BufRead, BufReader};
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex};
use std::thread;

pub struct LaunchCfg {
    pub runtime_dir: PathBuf,
    pub kernel: String,
    pub initrd: String,
    pub data_image: Option<PathBuf>,
    pub mem_mb: u32,
    pub smp: u32,
    pub accel: String,
    pub gpu: bool,
    pub bridge_port: u16,
    pub media_port: u16,
    pub proxy_port: u16,
    pub goproxy_port: u16,
    pub adb_port: u16,
    /// 副桥 hostfwd：宿主端口 → guest 桥端口（桥 2..N）
    pub side_bridges: Vec<(u16, u16)>,
    pub dns_port: u16,
    pub bridges: u32,
    pub verbose: bool,
}

pub struct Qemu {
    child: Child,
    lines: Arc<Mutex<VecDeque<String>>>,
    #[cfg(windows)]
    _job: Option<job::Job>,
}

impl Qemu {
    pub fn start(cfg: &LaunchCfg) -> Result<Self, String> {
        let exe = cfg.runtime_dir.join("qemu-system-x86_64.exe");
        if !exe.is_file() {
            return Err(format!("找不到 QEMU：{}", exe.display()));
        }
        for f in ["share"] {
            if !cfg.runtime_dir.join(f).exists() {
                return Err(format!("运行时缺件：{}", cfg.runtime_dir.join(f).display()));
            }
        }
        if !resolve(&cfg.runtime_dir, &cfg.kernel).is_file() {
            return Err(format!("内核不存在：{}", cfg.kernel));
        }
        if !resolve(&cfg.runtime_dir, &cfg.initrd).is_file() {
            return Err(format!("initrd 不存在：{}", cfg.initrd));
        }

        let mut netdev = format!(
            "user,id=n0,hostfwd=tcp:127.0.0.1:{}-:20080,hostfwd=tcp:127.0.0.1:{}-:{}",
            cfg.media_port, cfg.bridge_port, cfg.bridge_port
        );
        if cfg.proxy_port > 0 {
            netdev.push_str(&format!(",hostfwd=tcp:127.0.0.1:{}-:9978", cfg.proxy_port));
        }
        if cfg.goproxy_port > 0 {
            netdev.push_str(&format!(
                ",hostfwd=tcp:127.0.0.1:{}-:25266",
                cfg.goproxy_port
            ));
        }
        for (host, guest) in &cfg.side_bridges {
            netdev.push_str(&format!(
                ",hostfwd=tcp:127.0.0.1:{host}-:{guest}"
            ));
        }
        if cfg.adb_port > 0 {
            netdev.push_str(&format!(",hostfwd=tcp:127.0.0.1:{}-:5555", cfg.adb_port));
        }

        let append = format!(
            "console=ttyS0 rdinit=/init loglevel=4 tdata=1024m ctrl={} guardport={} bridges={} magnet=none{}",
            cfg.dns_port,
            cfg.bridge_port,
            cfg.bridges,
            if cfg.data_image.is_some() { " datadev=/dev/vda" } else { "" }
        );

        // TCG 默认单线程翻译；Android/ART 场景里多 vCPU 时启用 MTTCG，
        // 可让多个 vCPU 并行翻译，不必再被单线程 TCG 串行拖住。
        let accel_arg = if cfg.accel == "tcg"
            && std::env::var("CATCLAW_TCG_MULTI")
                .map(|v| v.trim() == "1" || v.eq_ignore_ascii_case("true"))
                .unwrap_or(false)
        {
            "tcg,thread=multi".to_string()
        }
        else
        {
            cfg.accel.clone()
        };
        // WHPX 下直接把宿主 CPU 特性透传给 guest（ART/ARM 转译都吃这些特性）；
        // TCG 不能用 host，继续用 max 保证兼容。
        let cpu_arg = if accel_arg.starts_with("whpx") { "host" } else { "max" };
        let mut args: Vec<String> = vec![
            "-M".into(),
            "q35".into(),
            "-cpu".into(),
            cpu_arg.into(),
            "-m".into(),
            cfg.mem_mb.to_string(),
            "-smp".into(),
            cfg.smp.to_string(),
            "-nographic".into(),
            "-accel".into(),
            accel_arg,
            "-L".into(),
            "share".into(),
            "-kernel".into(),
            cfg.kernel.clone(),
            "-initrd".into(),
            cfg.initrd.clone(),
            "-netdev".into(),
            netdev,
            "-device".into(),
            "virtio-net-pci,netdev=n0".into(),
        ];
        if cfg.gpu {
            args.push("-device".into());
            args.push("virtio-gpu-pci".into());
        }
        if let Some(image) = &cfg.data_image {
            if !image.is_file() {
                return Err(format!("持久盘镜像不存在：{}", image.display()));
            }
            args.push("-drive".into());
            args.push(format!(
                "file={},if=none,id=persist0,format=raw,cache=writeback",
                image.display()
            ));
            args.push("-device".into());
            args.push("virtio-blk-pci,drive=persist0".into());
        }
        args.push("-rtc".into());
        args.push("base=utc,clock=host".into());
        args.push("-append".into());
        args.push(append);

        let mut cmd = Command::new(&exe);
        cmd.current_dir(&cfg.runtime_dir)
            .args(&args)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped());
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            const CREATE_NO_WINDOW: u32 = 0x0800_0000;
            cmd.creation_flags(CREATE_NO_WINDOW);
        }
        let mut child = cmd
            .spawn()
            .map_err(|e| format!("启动 QEMU 失败：{e}"))?;

        let lines = Arc::new(Mutex::new(VecDeque::<String>::with_capacity(400)));
        // Windows：子进程挂进 Job Object（kill-on-close）。宿主被强杀时 OS 关句柄 →
        // QEMU 一起被带走，避免孤儿 VM 占端口/内存。
        #[cfg(windows)]
        let job = match job::Job::create_for(&child) {
            Ok(j) => Some(j),
            Err(e) => {
                eprintln!("[qemu] Job Object 创建失败（孤儿兜底不可用）：{e}");
                None
            }
        };
        if let Some(out) = child.stdout.take() {
            let sink = lines.clone();
            let verbose = cfg.verbose;
            thread::Builder::new()
                .name("qemu-stdout".into())
                .spawn(move || pump(out, sink, verbose))
                .ok();
        }
        if let Some(err) = child.stderr.take() {
            let sink = lines.clone();
            let verbose = cfg.verbose;
            thread::Builder::new()
                .name("qemu-stderr".into())
                .spawn(move || pump(err, sink, verbose))
                .ok();
        }

        eprintln!(
            "[art-host] qemu pid={} bridge=127.0.0.1:{} accel={}",
            child.id(),
            cfg.bridge_port,
            cfg.accel
        );
        Ok(Self {
            child,
            lines,
            #[cfg(windows)]
            _job: job,
        })
    }

    pub fn try_wait(&mut self) -> std::io::Result<Option<std::process::ExitStatus>> {
        self.child.try_wait()
    }

    /// 最近 `n` 行 guest 串口 / QEMU 日志（失败时给用户看现场）。
    pub fn tail(&self, n: usize) -> Vec<String> {
        let q = self.lines.lock().unwrap();
        q.iter().rev().take(n).rev().cloned().collect()
    }

    pub fn shutdown(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

impl Drop for Qemu {
    fn drop(&mut self) {
        self.shutdown();
    }
}

fn pump<R: std::io::Read + Send + 'static>(
    reader: R,
    sink: Arc<Mutex<VecDeque<String>>>,
    verbose: bool,
) {
    // 2026-12-21：串口日志绝对不能让读线程阻塞在 stderr 上。
    // guest 的自旋轮询会以几百行/秒往串口打字；旧实现直接在本线程 eprintln!，
    // 一旦宿主侧的 stderr 管道（C# DrainArtErrorAsync → art-bridge.log）稍有积压，
    // 这里的写就会阻塞 → 不再读 QEMU stdout 管道 → QEMU 串口写入阻塞 → guest 全员卡在
    // System.err 锁上（detailContent 超时 / 桥卡死 / 00:00 黑屏 / qemu 空转 1 核）。
    // 现在 stdout 永远被本线程及时读走；需要落盘的行走有界队列给独立打印线程，
    // 队列满就丢日志（并汇总一行 dropped 提示），宁丢日志也不反压 guest。
    let (tx, rx) = std::sync::mpsc::sync_channel::<String>(512);
    let _ = thread::Builder::new()
        .name("qemu-print".into())
        .spawn(move || {
            while let Ok(line) = rx.recv() {
                eprintln!("[qemu] {line}");
            }
        });
    let reader = BufReader::new(reader);
    let mut dropped: u64 = 0;
    let mut last_report = std::time::Instant::now();
    for line in reader.lines().map_while(|r| r.ok()) {
        {
            let mut q = sink.lock().unwrap();
            if q.len() >= 400 {
                q.pop_front();
            }
            q.push_back(line.clone());
        }
        if verbose || interesting(&line) {
            use std::sync::mpsc::TrySendError;
            match tx.try_send(line) {
                Ok(()) => {}
                Err(TrySendError::Full(_)) | Err(TrySendError::Disconnected(_)) => dropped += 1,
            }
            if dropped > 0 && last_report.elapsed() >= std::time::Duration::from_secs(5) {
                let _ = tx.try_send(format!("[art-host] 串口日志过多，已丢弃 {dropped} 行（不阻塞 guest）"));
                dropped = 0;
                last_report = std::time::Instant::now();
            }
        }
    }
}

fn resolve(base: &std::path::Path, path: &str) -> PathBuf {
    let pb = PathBuf::from(path);
    if pb.is_absolute() {
        pb
    } else {
        base.join(pb)
    }
}

fn interesting(line: &str) -> bool {    const KEYS: &[&str] = &[
        "guest begin",
        "binfmt",
        "native.bridge",
        "libndk",
        "artlaunch",
        "ready",
        "READY",
        "panic",
        "Kernel panic",
        "error",
        "Error",
        "FAIL",
        "exited",
        "桥",
        "WHPX",
        "whpx",
        "Hypervisor",
        "hypervisor",
        "accel",
    ];
    KEYS.iter().any(|key| line.contains(key))
}

/// 创建一个 Windows 稀疏文件（先 FSCTL_SET_SPARSE 再 SetLength，避免预分配整盘）。
/// 发布版首次启动用它建 16GB 持久盘；失败则退回普通 set_len（可能占盘，可接受）。
#[cfg(windows)]
pub fn create_sparse_image(path: &std::path::Path, size: u64) -> std::io::Result<()> {
    use std::ffi::c_void;
    use std::os::windows::io::AsRawHandle;

    type Handle = *mut c_void;
    const FSCTL_SET_SPARSE: u32 = 0x0009_00C4;

    #[link(name = "kernel32")]
    extern "system" {
        fn DeviceIoControl(
            device: Handle,
            code: u32,
            in_buf: *mut c_void,
            in_len: u32,
            out_buf: *mut c_void,
            out_len: u32,
            returned: *mut u32,
            overlapped: *mut c_void,
        ) -> i32;
    }

    let file = std::fs::OpenOptions::new()
        .create(true)
        .read(true)
        .write(true)
        .open(path)?;
    let handle = file.as_raw_handle() as Handle;
    let mut returned: u32 = 0;
    unsafe {
        let _ = DeviceIoControl(
            handle,
            FSCTL_SET_SPARSE,
            std::ptr::null_mut(),
            0,
            std::ptr::null_mut(),
            0,
            &mut returned,
            std::ptr::null_mut(),
        );
    }
    file.set_len(size)?;
    Ok(())
}

#[cfg(not(windows))]
pub fn create_sparse_image(path: &std::path::Path, size: u64) -> std::io::Result<()> {
    let file = std::fs::OpenOptions::new()
        .create(true)
        .read(true)
        .write(true)
        .open(path)?;
    file.set_len(size)?;
    Ok(())
}

/// Windows Job Object（kill-on-close）最小绑定：宿主进程被强杀时由内核回收 QEMU 子进程。
#[cfg(windows)]
mod job {
    use std::ffi::c_void;
    use std::os::windows::io::AsRawHandle;
    use std::process::Child;

    type Handle = *mut c_void;

    #[repr(C)]
    struct BasicLimitInformation {
        per_process_user_time_limit: i64,
        per_job_user_time_limit: i64,
        limit_flags: u32,
        minimum_working_set_size: usize,
        maximum_working_set_size: usize,
        active_process_limit: u32,
        affinity: usize,
        priority_class: u32,
        scheduling_class: u32,
    }

    #[repr(C)]
    struct IoCounters {
        read_operation_count: u64,
        write_operation_count: u64,
        other_operation_count: u64,
        read_transfer_count: u64,
        write_transfer_count: u64,
        other_transfer_count: u64,
    }

    #[repr(C)]
    struct ExtendedLimitInformation {
        basic_limit_information: BasicLimitInformation,
        io_info: IoCounters,
        process_memory_limit: usize,
        job_memory_limit: usize,
        peak_process_memory_used: usize,
        peak_job_memory_used: usize,
    }

    const JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: u32 = 0x0000_2000;
    const JOB_OBJECT_EXTENDED_LIMIT_INFORMATION: i32 = 9;

    #[link(name = "kernel32")]
    extern "system" {
        fn CreateJobObjectW(attributes: *mut c_void, name: *const u16) -> Handle;
        fn SetInformationJobObject(
            job: Handle,
            info_class: i32,
            info: *const c_void,
            info_len: u32,
        ) -> i32;
        fn AssignProcessToJobObject(job: Handle, process: Handle) -> i32;
        fn CloseHandle(handle: Handle) -> i32;
    }

    pub struct Job(Handle);

    impl Job {
        pub fn create_for(child: &Child) -> std::io::Result<Self> {
            unsafe {
                let handle = CreateJobObjectW(std::ptr::null_mut(), std::ptr::null());
                if handle.is_null() {
                    return Err(std::io::Error::last_os_error());
                }
                let mut info: ExtendedLimitInformation = std::mem::zeroed();
                info.basic_limit_information.limit_flags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                let ok = SetInformationJobObject(
                    handle,
                    JOB_OBJECT_EXTENDED_LIMIT_INFORMATION,
                    &info as *const _ as *const c_void,
                    std::mem::size_of::<ExtendedLimitInformation>() as u32,
                );
                if ok == 0 {
                    let err = std::io::Error::last_os_error();
                    CloseHandle(handle);
                    return Err(err);
                }
                let process = child.as_raw_handle() as Handle;
                if AssignProcessToJobObject(handle, process) == 0 {
                    let err = std::io::Error::last_os_error();
                    CloseHandle(handle);
                    return Err(err);
                }
                Ok(Self(handle))
            }
        }
    }

    impl Drop for Job {
        fn drop(&mut self) {
            unsafe {
                CloseHandle(self.0);
            }
        }
    }

    // 句柄只在本线程创建、Drop 时关闭；Qemu 会在线程间移动。
    unsafe impl Send for Job {}
}
