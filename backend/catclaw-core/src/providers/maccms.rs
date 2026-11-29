//! MacCMS V10 JSON 接口适配器（ac=list / ac=videolist）。

use crate::http::{HttpClient, DEFAULT_UA};
use crate::models::{Category, Episode, PlayInfo, PlayLine, VodItem};
use serde_json::Value;
use std::collections::BTreeMap;

fn build_url(api: &str, query: &str) -> String {
    let mut base = api.trim().trim_end_matches('/').to_string();
    base.push(if base.contains('?') { '&' } else { '?' });
    base.push_str(query);
    base
}

fn jstr(v: &Value, key: &str) -> String {
    match v.get(key) {
        Some(Value::String(s)) => s.clone(),
        Some(Value::Number(n)) => n.to_string(),
        Some(Value::Bool(b)) => b.to_string(),
        _ => String::new(),
    }
}

fn jopt(v: &Value, key: &str) -> Option<String> {
    let s = jstr(v, key);
    if s.trim().is_empty() {
        None
    } else {
        Some(s)
    }
}

fn jdouble(v: &Value, key: &str) -> f64 {
    match v.get(key) {
        Some(Value::Number(n)) => n.as_f64().unwrap_or(0.0),
        Some(Value::String(s)) => s.trim().parse::<f64>().unwrap_or(0.0),
        _ => 0.0,
    }
}

fn get_json(api: &str, query: &str, http: &HttpClient) -> Result<Value, String> {
    let url = build_url(api, query);
    let text = http.get_text(&url)?;
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    if trimmed.starts_with('<') {
        return Err("该站点返回 XML 数据，当前版本只支持 MacCMS JSON 接口".to_string());
    }
    serde_json::from_str::<Value>(trimmed).map_err(|e| format!("JSON 解析失败：{e}"))
}

fn list_array(root: &Value) -> Option<&Vec<Value>> {
    root.get("list")
        .and_then(|v| v.as_array())
        .or_else(|| root.get("data").and_then(|v| v.as_array()))
}

fn parse_item(v: &Value, source_id: &str, source_name: &str) -> Option<VodItem> {
    let id = jstr(v, "vod_id");
    if id.trim().is_empty() || id == "0" {
        return None;
    }
    let title = jstr(v, "vod_name");
    if title.trim().is_empty() {
        return None;
    }
    Some(VodItem {
        id,
        source_id: source_id.to_string(),
        source_name: source_name.to_string(),
        title,
        cover: jopt(v, "vod_pic"),
        category: jopt(v, "type_name"),
        year: jopt(v, "vod_year"),
        area: jopt(v, "vod_area"),
        remarks: jopt(v, "vod_remarks"),
        score: jdouble(v, "vod_score"),
        actors: jopt(v, "vod_actor"),
        director: jopt(v, "vod_director"),
        description: jopt(v, "vod_content").map(|s| strip_html(&s)),
    })
}

pub fn categories(api: &str, http: &HttpClient) -> Result<Vec<Category>, String> {
    let root = get_json(api, "ac=list", http)?;
    let mut out = Vec::new();
    if let Some(arr) = root.get("class").and_then(|v| v.as_array()) {
        for c in arr {
            let id = jstr(c, "type_id");
            let name = jstr(c, "type_name");
            if !id.is_empty() && !name.is_empty() {
                out.push(Category { id, name });
            }
        }
    }
    Ok(out)
}

pub fn items(
    api: &str,
    source_id: &str,
    source_name: &str,
    category_id: &str,
    page: usize,
    http: &HttpClient,
) -> Result<Vec<VodItem>, String> {
    let mut query = String::from("ac=videolist");
    if !category_id.is_empty() {
        query.push_str(&format!("&t={}", urlencoding::encode(category_id)));
    }
    query.push_str(&format!("&pg={}", page.max(1)));
    let root = get_json(api, &query, http)?;
    let mut out = Vec::new();
    if let Some(arr) = list_array(&root) {
        for v in arr {
            if let Some(item) = parse_item(v, source_id, source_name) {
                out.push(item);
            }
        }
    }
    Ok(out)
}

pub fn search(
    api: &str,
    source_id: &str,
    source_name: &str,
    keyword: &str,
    http: &HttpClient,
) -> Result<Vec<VodItem>, String> {
    let kw = keyword.trim();
    if kw.is_empty() {
        return Ok(Vec::new());
    }
    let query = format!("ac=videolist&wd={}", urlencoding::encode(kw));
    let root = get_json(api, &query, http)?;
    let mut out = Vec::new();
    if let Some(arr) = list_array(&root) {
        for v in arr {
            if let Some(item) = parse_item(v, source_id, source_name) {
                out.push(item);
            }
        }
    }
    Ok(out)
}

pub fn detail(
    api: &str,
    source_id: &str,
    source_name: &str,
    item_id: &str,
    http: &HttpClient,
) -> Result<(VodItem, Vec<PlayLine>), String> {
    let query = format!("ac=videolist&ids={}", urlencoding::encode(item_id));
    let root = get_json(api, &query, http)?;
    let arr = list_array(&root).ok_or("详情响应缺少 list 字段")?;
    let first = arr.first().ok_or("未找到影片详情")?;

    let item = parse_item(first, source_id, source_name).ok_or("详情数据缺少影片 ID")?;

    let from = jstr(first, "vod_play_from");
    let play_url = jstr(first, "vod_play_url");
    let names: Vec<&str> = from.split("$$$").map(|s| s.trim()).collect();
    let blocks: Vec<&str> = play_url.split("$$$").collect();

    let mut lines = Vec::new();
    for (i, block) in blocks.iter().enumerate() {
        let line_name = names
            .get(i)
            .filter(|s| !s.is_empty())
            .map(|s| s.to_string())
            .unwrap_or_else(|| format!("线路{}", i + 1));
        let mut episodes = Vec::new();
        for ep in block.split('#') {
            let ep = ep.trim();
            if ep.is_empty() {
                continue;
            }
            if let Some(pos) = ep.find('$') {
                let name = ep[..pos].trim();
                let url = ep[pos + 1..].trim();
                if url.is_empty() {
                    continue;
                }
                episodes.push(Episode {
                    name: if name.is_empty() {
                        format!("第{}集", episodes.len() + 1)
                    } else {
                        name.to_string()
                    },
                    url: url.to_string(),
                });
            }
        }
        if !episodes.is_empty() {
            lines.push(PlayLine {
                name: line_name,
                episodes,
            });
        }
    }

    Ok((item, lines))
}

pub fn resolve(
    api: &str,
    source_id: &str,
    source_name: &str,
    item_id: &str,
    line_index: usize,
    episode_index: usize,
    http: &HttpClient,
) -> Result<PlayInfo, String> {
    let (item, lines) = detail(api, source_id, source_name, item_id, http)?;
    let line = lines.get(line_index).ok_or("线路不存在")?;
    let ep = line.episodes.get(episode_index).ok_or("剧集不存在")?;
    let url = ep.url.clone();
    if url.trim().is_empty() {
        return Err("该集播放地址为空".to_string());
    }
    if url.starts_with("ed2k://") {
        return Err("该集是电驴(ed2k)链接，暂不支持在线播放".to_string());
    }
    if url.starts_with("magnet:") {
        return Err("该集是磁力链接，当前版本尚未接入 BT 引擎".to_string());
    }

    let mut headers = BTreeMap::new();
    headers.insert("Referer".to_string(), api.to_string());
    headers.insert("User-Agent".to_string(), DEFAULT_UA.to_string());

    let mut note = None;
    if url.starts_with("http")
        && !url.contains(".m3u8")
        && !url.contains(".mp4")
        && (url.contains(".html") || url.contains("/play/"))
    {
        note = Some("该地址疑似网页入口，当前版本尚未接入网页嗅探，可能无法直接播放".to_string());
    }

    Ok(PlayInfo {
        title: format!("{} {}", item.title, ep.name).trim().to_string(),
        url,
        headers,
        referer: Some(api.to_string()),
        user_agent: Some(DEFAULT_UA.to_string()),
        note,
    })
}

fn strip_html(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut in_tag = false;
    for ch in input.chars() {
        match ch {
            '<' => in_tag = true,
            '>' => in_tag = false,
            _ if !in_tag => out.push(ch),
            _ => {}
        }
    }
    out.replace("&nbsp;", " ")
        .replace("&amp;", "&")
        .replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&quot;", "\"")
        .trim()
        .to_string()
}
