//! TVBox / 影视仓订阅（明文 JSON）解析。
//!
//! 这一段直接对应 TVBox 源码里的 `ApiConfig.parseJson(...)`：
//! `sites` / `parses` / `spider` / `flags` / `hosts` / `rules` / `lives` / `doh`
//! 都先原样解析保留，而不是只截出 MacCMS 需要的字段。这样后续接入
//! TVBox spider 运行时（jar / JS / QuickJS）时，不需要再回头改订阅模型。
//!
//! 当前播放/检索运行时只实现了 `type=0/1`（MacCMS XML/JSON）；`type=3` 爬虫
//! 会保留元数据并在添加源时明确标记未支持，避免静默失败。

use serde::{Deserialize, Deserializer};
use serde_json::Value;

#[derive(Debug, Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct TvBoxConfig {
    #[serde(default)]
    name: Option<String>,
    /// TVBox 的全局 spider jar 地址（`url;md5;...` 形式也允许）。
    #[serde(default)]
    spider: Option<String>,
    #[serde(default)]
    wallpaper: Option<String>,
    #[serde(default)]
    sites: Vec<TvBoxSite>,
    #[serde(default)]
    parses: Vec<TvBoxParse>,
    #[serde(default)]
    flags: Vec<String>,
    #[serde(default)]
    hosts: Vec<String>,
    #[serde(default)]
    rules: Vec<Value>,
    #[serde(default)]
    lives: Vec<Value>,
    #[serde(default)]
    doh: Vec<Value>,
}

/// TVBox `sites[]` 的最小可用模型，字段名与 TVBox `SourceBean` 对齐。
#[derive(Debug, Deserialize, Default, Clone)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct TvBoxSite {
    #[serde(default)]
    pub key: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub api: String,
    #[serde(default, rename = "type")]
    pub site_type: i32,
    #[serde(default = "default_true", deserialize_with = "de_boolish")]
    pub searchable: bool,
    #[serde(default = "default_true", deserialize_with = "de_boolish")]
    pub quick_search: bool,
    #[serde(default = "default_true", deserialize_with = "de_boolish")]
    pub changeable: bool,
    #[serde(default = "default_true", deserialize_with = "de_boolish")]
    pub filterable: bool,
    #[serde(default, rename = "playUrl")]
    pub player_url: String,
    #[serde(default)]
    pub ext: Option<String>,
    #[serde(default)]
    pub jar: Option<String>,
    #[serde(default)]
    pub player_type: i32,
    #[serde(default)]
    pub categories: Option<Vec<String>>,
    #[serde(default)]
    pub timeout: i32,
    #[serde(default, rename = "click")]
    pub click_selector: String,
    #[serde(default)]
    pub style: String,
}

#[derive(Debug, Deserialize, Default, Clone)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct TvBoxParse {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub url: String,
    #[serde(default, rename = "type")]
    pub parse_type: i32,
    #[serde(default)]
    pub ext: Option<Value>,
}

#[allow(dead_code)]
pub struct ParsedConfig {
    pub name: Option<String>,
    pub spider: Option<String>,
    pub wallpaper: Option<String>,
    pub sites: Vec<TvBoxSite>,
    pub parses: Vec<TvBoxParse>,
    pub flags: Vec<String>,
    pub hosts: Vec<String>,
    pub rules: Vec<Value>,
    pub lives: Vec<Value>,
    pub doh: Vec<Value>,
}

pub fn parse(text: &str) -> Result<ParsedConfig, String> {
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    if !trimmed.starts_with('{') {
        return Err("订阅不是 JSON 格式（可能为加密源，当前版本未接入解密）".to_string());
    }
    let cfg: TvBoxConfig =
        serde_json::from_str(trimmed).map_err(|e| format!("TVBox 订阅解析失败：{e}"))?;
    if cfg.sites.is_empty() {
        return Err("订阅里没有 sites 字段或站点为空".to_string());
    }
    Ok(ParsedConfig {
        name: cfg.name.filter(|s| !s.trim().is_empty()),
        spider: cfg.spider.filter(|s| !s.trim().is_empty()),
        wallpaper: cfg.wallpaper.filter(|s| !s.trim().is_empty()),
        sites: cfg.sites,
        parses: cfg.parses,
        flags: cfg.flags,
        hosts: cfg.hosts,
        rules: cfg.rules,
        lives: cfg.lives,
        doh: cfg.doh,
    })
}

fn de_boolish<'de, D>(deserializer: D) -> Result<bool, D::Error>
where
    D: Deserializer<'de>,
{
    let value = Value::deserialize(deserializer)?;
    Ok(match value {
        Value::Bool(b) => b,
        Value::Number(n) => n.as_i64().unwrap_or(0) != 0,
        Value::String(s) => !s.is_empty() && s != "0" && !s.eq_ignore_ascii_case("false"),
        Value::Null => false,
        _ => true,
    })
}

fn default_true() -> bool {
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_sites_and_runtime_metadata() {
        let text = r#"
        {
          "name": "测试仓",
          "spider": "https://example.com/spider.jar;md5;abcdef",
          "wallpaper": "https://example.com/wall.jpg",
          "sites": [
            {
              "key": "json_site",
              "name": "JSON 站",
              "type": 1,
              "api": "https://example.com/api.php/provide/vod/",
              "searchable": 1,
              "filterable": 0,
              "ext": "{\"token\":\"x\"}",
              "categories": ["电影", "剧集"]
            },
            { "key": "spider_site", "name": "爬虫站", "type": 3, "api": "csp_Test" }
          ],
          "parses": [{ "name": "解析", "url": "https://example.com/parse", "type": 1 }],
          "flags": ["qq"],
          "hosts": ["a.example.com=b.example.com"],
          "rules": [{ "host": "example.com", "rule": ["rule"] }]
        }
        "#;

        let cfg = parse(text).expect("should parse");
        assert_eq!(cfg.name.as_deref(), Some("测试仓"));
        assert_eq!(cfg.sites.len(), 2);
        assert_eq!(cfg.sites[0].site_type, 1);
        assert_eq!(cfg.sites[0].categories.as_ref().unwrap().len(), 2);
        assert!(!cfg.sites[0].filterable);
        assert_eq!(cfg.sites[1].site_type, 3);
        assert!(cfg.spider.as_deref().unwrap().contains(";md5;"));
        assert_eq!(cfg.parses[0].parse_type, 1);
    }

    #[test]
    fn rejects_empty_sites_and_non_json() {
        assert!(parse(r#"{"sites":[]}"#).is_err());
        assert!(parse("not json").is_err());
    }
}
