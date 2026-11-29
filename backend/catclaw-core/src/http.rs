//! 极简 HTTP 客户端。统一 UA / 超时，失败带可读原因。

use std::sync::Arc;
use std::time::Duration;

pub const DEFAULT_UA: &str = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36 CatClawVideo/0.4";

pub struct HttpClient {
    agent: ureq::Agent,
}

impl HttpClient {
    pub fn new() -> Result<Self, String> {
        // ureq 的 native-tls 适配器必须显式挂到 Agent 上，否则 HTTPS 会报 no TLS backend。
        let connector = native_tls::TlsConnector::new()
            .map_err(|e| format!("初始化系统 TLS 失败：{e}"))?;
        let agent = ureq::AgentBuilder::new()
            .timeout(Duration::from_secs(20))
            .user_agent(DEFAULT_UA)
            .tls_connector(Arc::new(connector))
            .build();
        Ok(Self { agent })
    }

    pub fn get_text(&self, url: &str) -> Result<String, String> {
        if url.trim().is_empty() {
            return Err("地址为空".into());
        }
        let resp = self
            .agent
            .get(url)
            .call()
            .map_err(|e| format!("请求失败：{e}"))?;
        let text = resp
            .into_string()
            .map_err(|e| format!("读取响应失败：{e}"))?;
        Ok(text)
    }
}

/// 本地路径或 http(s) 地址统一取文本。
pub fn read_text(location: &str, http: &HttpClient) -> Result<String, String> {
    let loc = location.trim();
    if loc.starts_with("http://") || loc.starts_with("https://") {
        return http.get_text(loc);
    }
    let path = if let Some(rest) = loc.strip_prefix("file://") {
        urlencoding::decode(rest).unwrap_or_else(|_| rest.into()).into_owned()
    } else {
        loc.to_string()
    };
    std::fs::read_to_string(&path).map_err(|e| format!("读取本地源文件失败（{path}）：{e}"))
}
