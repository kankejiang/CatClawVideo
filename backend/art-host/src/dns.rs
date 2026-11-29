//! guest DNS 代答（宿主侧）。
//!
//! ⚠ 这里**不是** DNS 报文转发：guest 是极简 Android，没有 netd，bionic 不读
//! `/etc/resolv.conf`，slirp 自带的 `10.0.2.3:53` 也不可用。guest 里 `proppreload.so`
//! 的 dnsshim 接管了 `android_getaddrinfofornet`，真解析失败时用**两行文本协议**
//! 连宿主 `10.0.2.2:<ctrl>`（内核 cmdline 的 `ctrl=`）问一句：
//!
//! ```text
//! Q <host>\n   →   A <ip> [<ip> …]\n   或   NX\n
//! ```
//!
//! 解析在宿主侧用操作系统 resolver（`std::net::ToSocketAddrs`）完成；只回 IPv4，
//! 与 guest 只配了 v4 的栈一致。

use std::io::{BufRead, BufReader, Write};
use std::net::{TcpListener, TcpStream, ToSocketAddrs};
use std::thread;

/// 起代答线程，返回监听的宿主端口（填进内核 cmdline 的 `ctrl=`）。
pub fn spawn() -> std::io::Result<u16> {
    let listener = TcpListener::bind("127.0.0.1:0")?;
    let port = listener.local_addr()?.port();
    thread::Builder::new()
        .name("art-dns".into())
        .spawn(move || {
            for incoming in listener.incoming() {
                let Ok(stream) = incoming else { continue };
                thread::spawn(move || serve(stream));
            }
        })?;
    Ok(port)
}

fn serve(mut stream: TcpStream) {
    let Ok(read_half) = stream.try_clone() else {
        return;
    };
    let mut reader = BufReader::new(read_half);
    let mut line = String::new();
    if reader.read_line(&mut line).is_err() {
        return;
    }
    let line = line.trim();
    let Some(host) = line.strip_prefix("Q ") else {
        return;
    };
    let host = host.split_whitespace().next().unwrap_or("").trim();
    let answer = if host.is_empty() {
        "NX\n".to_string()
    } else {
        let mut ips: Vec<String> = Vec::new();
        if let Ok(addrs) = (host, 0u16).to_socket_addrs() {
            for addr in addrs {
                if let std::net::IpAddr::V4(v4) = addr.ip() {
                    let s = v4.to_string();
                    if !ips.contains(&s) {
                        ips.push(s);
                    }
                }
            }
        }
        if ips.is_empty() {
            "NX\n".to_string()
        } else {
            format!("A {}\n", ips.join(" "))
        }
    };
    let _ = stream.write_all(answer.as_bytes());
    let _ = stream.flush();
}
