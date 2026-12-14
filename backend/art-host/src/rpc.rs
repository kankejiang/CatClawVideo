//! guest 桥（`bridge.Server`）的行协议客户端。
//!
//! 协议与桌面 JRE 桥完全一致：一行一个 JSON，宿主写 `{"id":N,...}`，
//! 桥回一行带同一个 `id`；中间可能夹杂无 `id` 的上行事件（ui-dialog / ui-qr 等），
//! 读到不匹配的行就跳过。

use crate::jsonlite;
use std::io::{BufRead, BufReader, Write};
use std::net::{SocketAddr, TcpStream};
use std::time::Duration;

pub struct Bridge {
    writer: TcpStream,
    reader: BufReader<TcpStream>,
    read_timeout: Duration,
}

impl Bridge {
    /// 建连（连接超时 `connect_timeout`，读超时先给 4s，具体调用再覆盖）。
    pub fn connect(addr: SocketAddr, connect_timeout: Duration) -> std::io::Result<Self> {
        let stream = TcpStream::connect_timeout(&addr, connect_timeout)?;
        stream.set_nodelay(true)?;
        stream.set_write_timeout(Some(Duration::from_secs(30)))?;
        stream.set_read_timeout(Some(Duration::from_secs(4)))?;
        let reader_stream = stream.try_clone()?;
        Ok(Self {
            writer: stream,
            // 应答行可能带几 MB 的 result（detailContent/categoryContent）；
            // 默认 8KB 缓冲会让 read_line 多很多次 syscall，这里放大到 64KB。
            reader: BufReader::with_capacity(64 * 1024, reader_stream),
            read_timeout: Duration::from_secs(4),
        })
    }

    fn set_read_timeout(&mut self, timeout: Duration) -> std::io::Result<()> {
        // set_read_timeout 是每个调用一次 syscall；同一超时值重复设置没意义。
        if self.read_timeout == timeout {
            return Ok(());
        }
        self.reader.get_ref().set_read_timeout(Some(timeout))?;
        self.read_timeout = timeout;
        Ok(())
    }

    fn send_line(&mut self, line: &str) -> std::io::Result<()> {
        self.writer.write_all(line.as_bytes())?;
        self.writer.write_all(b"\n")?;
        self.writer.flush()
    }

    /// 就绪探针：发一次 ping，4s 内收到 `"ok":true` 算通。
    ///
    /// ⚠ 不能把「TCP 连上」当就绪：QEMU slirp 自己会把三次握手做完，
    /// 此时 guest 里桥可能还没 listen（旧 C# 侧也是用真 ping 当判据）。
    #[allow(dead_code)]
    pub fn ping(&mut self) -> bool {
        self.ping_timeout(Duration::from_secs(4))
    }

    /// 带读超时的 ping（启动探测时用短超时，别为了一次未就绪白等 4s）。
    pub fn ping_timeout(&mut self, timeout: Duration) -> bool {
        let _ = self.set_read_timeout(timeout);
        if self.send_line("{\"id\":0,\"op\":\"ping\"}").is_err() {
            return false;
        }
        let mut line = String::new();
        match self.reader.read_line(&mut line) {
            Ok(0) => false,
            Ok(_) => jsonlite::is_ok(&line),
            Err(_) => false,
        }
    }

    /// 发一条请求并等同 id 应答（返回原始行，调用方自己判 ok/摘要）。
    pub fn call(&mut self, id: u64, body: &str, timeout: Duration) -> Result<String, String> {
        self.set_read_timeout(timeout)
            .map_err(|e| format!("设置读超时失败：{e}"))?;
        self.send_line(&format!("{{\"id\":{id},{body}}}"))
            .map_err(|e| format!("发送失败：{e}"))?;
        loop {
            let mut line = String::new();
            match self.reader.read_line(&mut line) {
                Ok(0) => return Err("桥连接已断开（EOF）".into()),
                Ok(_) => {
                    if jsonlite::line_id(&line) == Some(id) {
                        return Ok(line);
                    }
                    // 无 id 的上行事件 / 其它应答：跳过
                }
                Err(e) => return Err(format!("读应答失败：{e}")),
            }
        }
    }
}
