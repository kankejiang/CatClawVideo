//! C ABI：WinUI 侧只依赖这四个导出函数，参数/返回值均为 UTF-8 JSON 文本。

use crate::api::{self, AppState};
use serde_json::{json, Value};
use std::ffi::{c_char, c_void, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;

fn envelope(result: Result<Value, String>) -> String {
    match result {
        Ok(v) => json!({ "ok": true, "data": v }).to_string(),
        Err(e) => json!({ "ok": false, "error": { "code": "core_error", "message": e } }).to_string(),
    }
}

fn to_c_string(text: String) -> *mut c_char {
    let safe = text.replace('\0', " ");
    CString::new(safe)
        .map(|c| c.into_raw())
        .unwrap_or(std::ptr::null_mut())
}

fn panic_message(p: Box<dyn std::any::Any + Send>) -> String {
    if let Some(s) = p.downcast_ref::<&str>() {
        (*s).to_string()
    } else if let Some(s) = p.downcast_ref::<String>() {
        s.clone()
    } else {
        "Rust 核心发生未知 panic".to_string()
    }
}

/// 创建核心实例。`root` 传空/NULL 时使用 `%LOCALAPPDATA%\CatClawVideo`。
#[no_mangle]
pub extern "C" fn catclaw_create(root: *const c_char) -> *mut c_void {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let root = if root.is_null() {
            None
        } else {
            let s = unsafe { CStr::from_ptr(root) }.to_string_lossy().trim().to_string();
            if s.is_empty() {
                None
            } else {
                Some(PathBuf::from(s))
            }
        };
        AppState::new(root)
    }));
    match result {
        Ok(Ok(state)) => Box::into_raw(Box::new(state)) as *mut c_void,
        Ok(Err(e)) => {
            eprintln!("[catclaw] 初始化失败：{e}");
            std::ptr::null_mut()
        }
        Err(p) => {
            eprintln!("[catclaw] 初始化 panic：{}", panic_message(p));
            std::ptr::null_mut()
        }
    }
}

/// 调用核心方法。返回的字符串必须用 `catclaw_free_string` 释放。
#[no_mangle]
pub extern "C" fn catclaw_call(
    handle: *mut c_void,
    method: *const c_char,
    args: *const c_char,
) -> *mut c_char {
    if handle.is_null() {
        return to_c_string(envelope(Err("核心实例未初始化".to_string())));
    }
    let result = catch_unwind(AssertUnwindSafe(|| {
        let method = if method.is_null() {
            String::new()
        } else {
            unsafe { CStr::from_ptr(method) }.to_string_lossy().into_owned()
        };
        let args_text = if args.is_null() {
            "{}".to_string()
        } else {
            unsafe { CStr::from_ptr(args) }.to_string_lossy().into_owned()
        };
        let args: Value = if args_text.trim().is_empty() {
            json!({})
        } else {
            serde_json::from_str(&args_text)
                .map_err(|e| format!("参数不是合法 JSON：{e}"))?
        };
        let state = unsafe { &*(handle as *const AppState) };
        api::call(state, &method, &args)
    }));
    match result {
        Ok(r) => to_c_string(envelope(r)),
        Err(p) => to_c_string(envelope(Err(format!(
            "核心 panic：{}",
            panic_message(p)
        )))),
    }
}

/// 释放 `catclaw_call` 返回的字符串。
#[no_mangle]
pub extern "C" fn catclaw_free_string(s: *mut c_char) {
    if s.is_null() {
        return;
    }
    unsafe {
        drop(CString::from_raw(s));
    }
}

/// 销毁核心实例（会先销毁播放器）。
#[no_mangle]
pub extern "C" fn catclaw_destroy(handle: *mut c_void) {
    if handle.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| unsafe {
        drop(Box::from_raw(handle as *mut AppState));
    }));
}

/// 版本号（纯文本，调用方负责 free）。
#[no_mangle]
pub extern "C" fn catclaw_version() -> *mut c_char {
    to_c_string(env!("CARGO_PKG_VERSION").to_string())
}
