//! libmpv FFI 播放内核。mpv 渲染到调用方提供的子 HWND（`--wid`），
//! 由 mpv 自己走 gpu-next / d3d11，保留 HDR / 杜比视界 tone-map 能力。

use libloading::Library;
use serde_json::{json, Value};
use std::collections::BTreeMap;
use std::ffi::{c_char, c_int, c_void, CStr, CString};
use std::path::PathBuf;
use std::sync::OnceLock;

type MpvHandle = *mut c_void;

struct MpvApi {
    _lib: Library,
    create: unsafe extern "C" fn() -> MpvHandle,
    initialize: unsafe extern "C" fn(MpvHandle) -> c_int,
    set_option_string: unsafe extern "C" fn(MpvHandle, *const c_char, *const c_char) -> c_int,
    set_property_string: unsafe extern "C" fn(MpvHandle, *const c_char, *const c_char) -> c_int,
    get_property_string: unsafe extern "C" fn(MpvHandle, *const c_char) -> *mut c_char,
    command: unsafe extern "C" fn(MpvHandle, *const *const c_char) -> c_int,
    free: unsafe extern "C" fn(*mut c_void),
    terminate_destroy: unsafe extern "C" fn(MpvHandle),
    error_string: unsafe extern "C" fn(c_int) -> *const c_char,
}

// mpv 客户端 API 本身是线程安全的；函数指针与 Library 句柄只读。
unsafe impl Send for MpvApi {}
unsafe impl Sync for MpvApi {}

fn candidates() -> Vec<PathBuf> {
    let mut out = Vec::new();
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            out.push(dir.join("mpv-2.dll"));
            out.push(dir.join("native").join("mpv-2.dll"));
        }
    }
    if let Ok(cwd) = std::env::current_dir() {
        out.push(cwd.join("mpv-2.dll"));
        out.push(cwd.join("native").join("mpv-2.dll"));
        out.push(cwd.join("..").join("native").join("mpv-2.dll"));
    }
    out
}

fn api() -> Result<&'static MpvApi, String> {
    static API: OnceLock<Result<MpvApi, String>> = OnceLock::new();
    match API.get_or_init(load_api) {
        Ok(a) => Ok(a),
        Err(e) => Err(e.clone()),
    }
}

fn load_api() -> Result<MpvApi, String> {
    let mut last_err = String::from("未找到 mpv-2.dll");
    for path in candidates() {
        if !path.exists() {
            continue;
        }
        match unsafe { Library::new(&path) } {
            Ok(lib) => {
                let api = unsafe { bind(lib) };
                return api.map_err(|e| format!("加载 {} 失败：{e}", path.display()));
            }
            Err(e) => last_err = format!("加载 {} 失败：{e}", path.display()),
        }
    }
    Err(last_err)
}

unsafe fn sym<T: Copy>(lib: &Library, name: &str) -> Result<T, String> {
    lib.get::<T>(name.as_bytes())
        .map(|s| *s)
        .map_err(|e| format!("缺少导出函数 {name}：{e}"))
}

unsafe fn bind(lib: Library) -> Result<MpvApi, String> {
    let api = MpvApi {
        create: sym(&lib, "mpv_create")?,
        initialize: sym(&lib, "mpv_initialize")?,
        set_option_string: sym(&lib, "mpv_set_option_string")?,
        set_property_string: sym(&lib, "mpv_set_property_string")?,
        get_property_string: sym(&lib, "mpv_get_property_string")?,
        command: sym(&lib, "mpv_command")?,
        free: sym(&lib, "mpv_free")?,
        terminate_destroy: sym(&lib, "mpv_terminate_destroy")?,
        error_string: sym(&lib, "mpv_error_string")?,
        _lib: lib,
    };
    Ok(api)
}

pub fn available() -> Result<(), String> {
    api().map(|_| ())
}

pub struct Player {
    api: &'static MpvApi,
    handle: MpvHandle,
    hwnd: isize,
}

unsafe impl Send for Player {}

fn cstr(s: &str) -> Result<CString, String> {
    CString::new(s).map_err(|_| "参数包含非法字符".to_string())
}

impl Player {
    pub fn new(hwnd: isize) -> Result<Self, String> {
        if hwnd == 0 {
            return Err("未提供有效的视频窗口句柄".to_string());
        }
        let api = api()?;
        let handle = unsafe { (api.create)() };
        if handle.is_null() {
            return Err("mpv_create 返回空句柄".to_string());
        }
        let player = Self { api, handle, hwnd };
        player.set_option("wid", &hwnd.to_string())?;
        player.set_option("vo", "gpu-next")?;
        player.set_option("gpu-api", "d3d11")?;
        player.set_option("hwdec", "auto-safe")?;
        player.set_option("keep-open", "yes")?;
        player.set_option("osc", "no")?;
        player.set_option("input-default-bindings", "yes")?;
        player.set_option("input-vo-keyboard", "yes")?;
        player.set_option("cache", "yes")?;
        player.set_option("demuxer-max-bytes", "512MiB")?;
        player.set_option("demuxer-readahead-secs", "20")?;
        player.set_option("volume", "100")?;
        player.set_option("hdr-compute-peak", "yes")?;
        player.set_option("target-colorspace-hint", "yes")?;
        let rc = unsafe { (api.initialize)(handle) };
        if rc < 0 {
            let msg = player.err(rc);
            unsafe { (api.terminate_destroy)(handle) };
            return Err(format!("mpv 初始化失败：{msg}"));
        }
        Ok(player)
    }

    fn err(&self, code: c_int) -> String {
        unsafe {
            let p = (self.api.error_string)(code);
            if p.is_null() {
                format!("错误码 {code}")
            } else {
                CStr::from_ptr(p).to_string_lossy().into_owned()
            }
        }
    }

    fn set_option(&self, name: &str, value: &str) -> Result<(), String> {
        let n = cstr(name)?;
        let v = cstr(value)?;
        let rc = unsafe { (self.api.set_option_string)(self.handle, n.as_ptr(), v.as_ptr()) };
        if rc < 0 {
            Err(format!("设置 mpv 选项 {name} 失败：{}", self.err(rc)))
        } else {
            Ok(())
        }
    }

    fn set_prop(&self, name: &str, value: &str) -> Result<(), String> {
        let n = cstr(name)?;
        let v = cstr(value)?;
        let rc = unsafe { (self.api.set_property_string)(self.handle, n.as_ptr(), v.as_ptr()) };
        if rc < 0 {
            Err(format!("设置 mpv 属性 {name} 失败：{}", self.err(rc)))
        } else {
            Ok(())
        }
    }

    fn get_prop(&self, name: &str) -> Option<String> {
        let n = cstr(name).ok()?;
        unsafe {
            let p = (self.api.get_property_string)(self.handle, n.as_ptr());
            if p.is_null() {
                return None;
            }
            let s = CStr::from_ptr(p).to_string_lossy().into_owned();
            (self.api.free)(p as *mut c_void);
            Some(s)
        }
    }

    fn get_f64(&self, name: &str) -> Option<f64> {
        self.get_prop(name)?.trim().parse::<f64>().ok()
    }

    fn get_flag(&self, name: &str) -> bool {
        matches!(
            self.get_prop(name).as_deref().map(|s| s.trim()),
            Some("yes") | Some("true") | Some("1")
        )
    }

    fn run(&self, args: &[&str]) -> Result<(), String> {
        let owned: Result<Vec<CString>, String> = args.iter().map(|a| cstr(a)).collect();
        let owned = owned?;
        let mut ptrs: Vec<*const c_char> = owned.iter().map(|c| c.as_ptr()).collect();
        ptrs.push(std::ptr::null());
        let rc = unsafe { (self.api.command)(self.handle, ptrs.as_ptr()) };
        if rc < 0 {
            Err(format!("mpv 命令执行失败：{}", self.err(rc)))
        } else {
            Ok(())
        }
    }

    pub fn load(&self, url: &str, headers: &BTreeMap<String, String>, _title: &str) -> Result<(), String> {
        if url.trim().is_empty() {
            return Err("播放地址为空".to_string());
        }
        // 2027-01-02：壳的本地代理 m3u8（http://127.0.0.1:端口/proxy?do=m3u8&url=上游&headers=base64）
        // 在进 mpv 前解包成上游直连，请求头由 mpv 的 http-header-fields 携带。
        // 原因：经代理时 m3u8 把分片与 AES 密钥写回 guest 9978 再 302，这条链路在播放器里播约 10 秒
        // 会让 mpv 内部崩在 0xc0000005（offset 0xfade83）；直连上游同一流实测稳定。
        let (url, headers_owned) = unwrap_proxy_m3u8(url, headers);
        // ⚠ mpv 的 http-header-fields 是「逗号分隔的字符串列表」：Cookie / UA 里本身带逗号时
        // （夸克盘 Cookie 的 `Expires=Sun, 20-Dec-2026 ...`；夸克 UA 的 `(KHTML, like Gecko)`），
        // 直接 join(",") 会把一条头劈成几条 → 服务端回 HTTP 400 → 画面停在 00:00 黑屏。
        // 2026-12-20 用 libmpv 实测：未转义 400，`,`→`\,` 转义后正常拿到 duration=2705s。
        let esc = |s: &str| -> String {
            let mut out = String::with_capacity(s.len() + 8);
            for ch in s.chars() {
                match ch {
                    '\\' => out.push_str("\\\\"),
                    ',' => out.push_str("\\,"),
                    '\r' | '\n' => out.push(' '),
                    _ => out.push(ch),
                }
            }
            out
        };
        let header_text = headers_owned
            .iter()
            .filter(|(k, v)| !k.trim().is_empty() && !v.trim().is_empty())
            .map(|(k, v)| format!("{}: {}", esc(k), esc(v)))
            .collect::<Vec<_>>()
            .join(",");
        // 先清空再设置，避免上一条流的请求头残留。
        let _ = self.set_prop("http-header-fields", &header_text);
        let url = encode_url_spaces(&url);
        if std::env::var_os("CATCLAW_PLAYER_TRACE").map(|v| v == "1").unwrap_or(false) {
            use std::io::Write;
            if let Ok(mut f) = std::fs::OpenOptions::new()
                .create(true)
                .append(true)
                .open(std::env::temp_dir().join("catclaw-player-trace.log"))
            {
                let _ = writeln!(f, ">>> mpv loadfile url={} header-fields={}", url, header_text);
            }
        }
        self.run(&["loadfile", &url, "replace"])
    }

    /// <summary>
    /// 带起播位置的 load（续播用）。mpv 的 <c>start</c> 是文件级选项，
    /// 在 loadfile 之前设置就会对接下来这条文件生效。
    /// </summary>
    pub fn load_with_start(
        &self,
        url: &str,
        headers: &BTreeMap<String, String>,
        title: &str,
        start_seconds: f64,
    ) -> Result<(), String> {
        if start_seconds > 1.0 {
            let _ = self.set_prop("start", &format!("{start_seconds:.3}"));
        } else {
            let _ = self.set_prop("start", "0");
        }
        self.load(url, headers, title)
    }

    /// <summary>通用属性写入（倍速 / 画面比例 / 音轨 / 字幕轨 / 字幕延迟…）。</summary>
    pub fn set(&self, name: &str, value: &str) -> Result<(), String> {
        if name.trim().is_empty() {
            return Err("属性名为空".to_string());
        }
        // 播放器还没 load 时设置 speed 之类会被 mpv 拒绝，这里统一吞掉「暂时不可写」的情况，
        // 由 UI 在 load 完成后再补一次（属性本身是持久的）。
        self.set_prop(name, value)
    }

    /// <summary>
    /// 枚举音轨 / 字幕轨。
    /// <para>用 <c>track-list/count</c> + <c>track-list/N/xxx</c> 子属性逐项读，而不是
    /// 读整个 <c>track-list</c> 节点 —— 后者要 MPV_FORMAT_NODE 才能取，这里只用字符串属性，
    /// FFI 面最小。</para>
    /// </summary>
    pub fn tracks(&self) -> Value {
        let count = self
            .get_prop("track-list/count")
            .and_then(|s| s.trim().parse::<i64>().ok())
            .unwrap_or(0)
            .clamp(0, 64);
        let mut audio = Vec::new();
        let mut sub = Vec::new();
        let mut video = Vec::new();
        for i in 0..count {
            let kind = self.get_prop(&format!("track-list/{i}/type")).unwrap_or_default();
            let track = json!({
                "id": self.get_prop(&format!("track-list/{i}/id"))
                    .and_then(|s| s.trim().parse::<i64>().ok())
                    .unwrap_or(0),
                "type": kind.trim(),
                "lang": self.get_prop(&format!("track-list/{i}/lang")).unwrap_or_default().trim(),
                "title": self.get_prop(&format!("track-list/{i}/title")).unwrap_or_default().trim(),
                "codec": self.get_prop(&format!("track-list/{i}/codec")).unwrap_or_default().trim(),
                "selected": self.get_flag(&format!("track-list/{i}/selected")),
                "external": self.get_flag(&format!("track-list/{i}/external")),
            });
            match kind.trim() {
                "audio" => audio.push(track),
                "sub" | "subtitle" => sub.push(track),
                "video" => video.push(track),
                _ => {}
            }
        }
        json!({
            "audio": audio,
            "sub": sub,
            "video": video,
            "count": count,
        })
    }

    /// <summary>挂一条外挂字幕（弹幕也用这条：生成 ASS 后当第二字幕轨挂上去）。</summary>
    pub fn sub_add(&self, url: &str, title: &str, select: bool, lang: &str) -> Result<(), String> {
        if url.trim().is_empty() {
            return Err("字幕地址为空".to_string());
        }
        let flag = if select { "select" } else { "auto" };
        let title = if title.trim().is_empty() { "外挂字幕" } else { title };
        let lang = if lang.trim().is_empty() { "chi" } else { lang };
        self.run(&["sub-add", url, flag, title, lang])
    }

    /// <summary>摘掉一条外挂字幕轨（关弹幕时只摘弹幕那条，不动对白字幕）。</summary>
    pub fn sub_remove(&self, id: i64) -> Result<(), String> {
        if id <= 0 {
            return Err("轨道号无效".to_string());
        }
        self.run(&["sub-remove", &id.to_string()])
    }

    /// <summary>画面上的短提示（直播码率/分辨率叠层、换线提示都走它）。</summary>
    pub fn osd(&self, text: &str, duration_ms: u64) -> Result<(), String> {
        let ms = duration_ms.clamp(300, 30_000).to_string();
        self.run(&["show-text", text, &ms, "0"])
    }

    /// <summary>截屏到文件（诊断用）。</summary>
    pub fn screenshot(&self, path: &str) -> Result<(), String> {
        if path.trim().is_empty() {
            return Err("截屏路径为空".to_string());
        }
        if let Some(dir) = std::path::Path::new(path).parent() {
            let _ = std::fs::create_dir_all(dir);
        }
        self.run(&["screenshot-to-file", path, "video"])
    }

    pub fn state(&self) -> Value {
        let time_pos = self.get_f64("time-pos");
        let duration = self.get_f64("duration");
        let paused = self.get_flag("pause");
        let idle = self.get_flag("idle-active");
        let eof = self.get_flag("eof-reached");
        let volume = self.get_f64("volume").unwrap_or(100.0);
        let width = self.get_f64("dwidth").unwrap_or(0.0) as i64;
        let height = self.get_f64("dheight").unwrap_or(0.0) as i64;
        let title = self.get_prop("media-title").unwrap_or_default();
        // 播放器能力回读：UI 的倍速/比例/字幕控件要显示真实状态，不能只信自己发的值。
        json!({
            "timePos": time_pos,
            "duration": duration,
            "paused": paused,
            "idle": idle,
            "eof": eof,
            "volume": volume,
            "width": width,
            "height": height,
            "title": title,
            "hwnd": self.hwnd,
            "speed": self.get_f64("speed").unwrap_or(1.0),
            "aid": self.get_prop("aid").unwrap_or_default().trim(),
            "sid": self.get_prop("sid").unwrap_or_default().trim(),
            "aspect": self.get_prop("video-aspect-override").unwrap_or_default().trim(),
            "subDelay": self.get_f64("sub-delay").unwrap_or(0.0),
            "subScale": self.get_f64("sub-scale").unwrap_or(1.0),
            "subVisibility": self.get_flag("sub-visibility"),
            "videoFormat": self.get_prop("video-format").unwrap_or_default().trim(),
            "audioCodec": self.get_prop("audio-codec-name").unwrap_or_default().trim(),
            "bitrate": self.get_f64("video-bitrate").unwrap_or(0.0),
        })
    }

    pub fn set_paused(&self, paused: bool) -> Result<(), String> {
        self.set_prop("pause", if paused { "yes" } else { "no" })
    }

    pub fn seek(&self, seconds: f64) -> Result<(), String> {
        self.run(&["seek", &format!("{seconds:.3}"), "absolute"])
    }

    pub fn set_volume(&self, volume: f64) -> Result<(), String> {
        self.set_prop("volume", &format!("{:.1}", volume.clamp(0.0, 150.0)))
    }

    pub fn stop(&self) -> Result<(), String> {
        self.run(&["stop"])
    }

    pub fn destroy(self) {
        // 同步销毁：mpv_terminate_destroy 会阻塞到 demuxer/解码/渲染线程全部退出、渲染链拆完才返回。
        // 2027-01-02 切源闪退根因：这里原来把 terminate_destroy 扔到后台线程后立即返回，调用方
        // （StopMpv）随即 DestroyWindow 拆掉 mpv 子窗口、并立刻 player.create 建新的实例 ——
        // 旧实例还在访问已销毁的窗口/swapchain，与新的 D3D11 渲染链重叠 → mpv-2.dll 0xc0000005。
        // 宁可多等一两百毫秒同步拆干净，也不要两个 mpv 生命周期交叉。
        unsafe { (self.api.terminate_destroy)(self.handle) };
    }
}

/// 把 URL 里的裸空格编码成 `%20`。
///
/// 「夸父原1」的壳流地址文件名带空格（`…/仙逆/166 4K.mp4`）。原样交给 mpv 的 `loadfile`
/// 时它不会自己补编码：请求根本发不出去（宿主 Art 代理收不到任何请求 → 00:00 黑屏）。
/// 同一路径下无空格的「夸父原2」（`E167.mp4`）能正常 206 播放。
/// 中文等非 ASCII 字符 mpv 会自己百分号编码，这里只补它漏掉的空格。
fn encode_url_spaces(url: &str) -> String {
    if url.contains(' ') {
        url.replace(' ', "%20")
    } else {
        url.to_string()
    }
}


/// 把壳的本地代理 m3u8 解包成上游直连地址 + 请求头。非本地代理 / 非 m3u8 原样返回。
fn unwrap_proxy_m3u8(
    url: &str,
    headers: &BTreeMap<String, String>,
) -> (String, BTreeMap<String, String>) {
    let s = url.trim();
    let is_local = s.starts_with("http://127.0.0.1:") || s.starts_with("http://localhost:");
    if !is_local {
        return (url.to_string(), headers.clone());
    }
    let Some(qpos) = s.find('?') else {
        return (url.to_string(), headers.clone());
    };
    if !s[..qpos].ends_with("/proxy") {
        return (url.to_string(), headers.clone());
    }
    let mut inner: Option<String> = None;
    let mut do_val = String::new();
    let mut hdr_b64: Option<String> = None;
    for part in s[qpos + 1..].split('&') {
        let mut it = part.splitn(2, '=');
        let k = percent_decode(it.next().unwrap_or(""));
        let v = percent_decode(it.next().unwrap_or(""));
        match k.as_str() {
            "url" => inner = Some(v),
            "do" => do_val = v,
            "headers" => hdr_b64 = Some(v),
            _ => {}
        }
    }
    let Some(inner) = inner else {
        return (url.to_string(), headers.clone());
    };
    let is_m3u8 = do_val.eq_ignore_ascii_case("m3u8") || inner.to_lowercase().contains(".m3u8");
    if !is_m3u8 || !(inner.starts_with("http://") || inner.starts_with("https://")) {
        return (url.to_string(), headers.clone());
    }
    let mut merged = headers.clone();
    if let Some(b) = hdr_b64 {
        if !b.is_empty() {
            if let Some(bytes) = base64_decode(&b) {
                let text = String::from_utf8_lossy(&bytes).to_string();
                for (k, v) in parse_header_blob(&text) {
                    merged.insert(k, v);
                }
            }
        }
    }
    (inner, merged)
}

fn percent_decode(s: &str) -> String {
    urlencoding::decode(s).map(|c| c.into_owned()).unwrap_or_else(|_| s.to_string())
}

fn base64_decode(s: &str) -> Option<Vec<u8>> {
    fn val(c: u8) -> Option<u32> {
        match c {
            b'A'..=b'Z' => Some((c - b'A') as u32),
            b'a'..=b'z' => Some((c - b'a' + 26) as u32),
            b'0'..=b'9' => Some((c - b'0' + 52) as u32),
            b'+' | b'-' => Some(62),
            b'/' | b'_' => Some(63),
            _ => None,
        }
    }
    let mut out = Vec::new();
    let mut acc = 0u32;
    let mut bits = 0u32;
    for &c in s.as_bytes() {
        if c == b'=' || c.is_ascii_whitespace() {
            continue;
        }
        let v = val(c)?;
        acc = (acc << 6) | v;
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push(((acc >> bits) & 0xFF) as u8);
        }
    }
    Some(out)
}

/// 解析 "User-Agent:xxx;webank/1.0;Referer:yyy"：分号后形如 "Header:" 才开新键，其余拼回上一项的值。
fn parse_header_blob(text: &str) -> Vec<(String, String)> {
    let mut result: Vec<(String, String)> = Vec::new();
    for seg in text.split(';') {
        let seg_t = seg.trim();
        if seg_t.is_empty() {
            continue;
        }
        let head_ok = match seg_t.find(':') {
            Some(ci) if ci > 0 && ci < 32 => {
                let k = &seg_t[..ci];
                k.chars().all(|c| c.is_ascii_alphanumeric() || c == '-')
            }
            _ => false,
        };
        if head_ok {
            let ci = seg_t.find(':').unwrap();
            let k = seg_t[..ci].trim().to_string();
            // 头值在壳的编码里又套了一层 URL 编码（形如 http%3A%2F%2F…、Mozilla%2F5.0+%28…），
            // 不还原会把编码串直接发给上游 → 防盗链 403。
            let raw_v = seg_t[ci + 1..].trim().replace('+', " ");
            let v = percent_decode(&raw_v);
            result.push((k, v));
        } else if let Some(last) = result.last_mut() {
            last.1.push(';');
            last.1.push_str(seg_t);
        }
    }
    result
}

#[cfg(test)]
mod tests {
    use super::encode_url_spaces;

    #[test]
    fn encodes_spaces_in_url() {
        assert_eq!(
            encode_url_spaces("http://127.0.0.1:19602/proxy/play/夸父盘/仙逆/166 4K.mp4"),
            "http://127.0.0.1:19602/proxy/play/夸父盘/仙逆/166%204K.mp4"
        );
        assert_eq!(
            encode_url_spaces("https://video-play-h-zb.drive.quark.cn/qv/x/media.m3u8?auth_key=1-2"),
            "https://video-play-h-zb.drive.quark.cn/qv/x/media.m3u8?auth_key=1-2"
        );
    }
}
