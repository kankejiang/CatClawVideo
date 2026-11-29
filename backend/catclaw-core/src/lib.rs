//! CatClawVideo 原生核心：源聚合、持久化、libmpv 播放，统一经 C ABI 暴露给 WinUI。

mod api;
mod ffi;
mod http;
mod models;
mod player;
mod providers;
mod store;

pub use ffi::*;
