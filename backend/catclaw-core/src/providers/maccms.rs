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

fn fetch_text(api: &str, query: &str, http: &HttpClient) -> Result<String, String> {
    let url = build_url(api, query);
    http.get_text(&url)
}

fn is_xml_text(text: &str) -> bool {
    text.trim_start_matches('\u{feff}').trim_start().starts_with('<')
}

// ── MacCMS V10 XML 解析（不引入额外 XML crate，格式固定且简单）────────────

fn strip_cdata(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    let mut rest = raw;
    while let Some(start) = rest.find("<![CDATA[") {
        out.push_str(&rest[..start]);
        let after = &rest[start + 9..];
        if let Some(end) = after.find("]]>") {
            out.push_str(&after[..end]);
            rest = &after[end + 3..];
        } else {
            out.push_str(after);
            rest = "";
            break;
        }
    }
    out.push_str(rest);
    out
}

fn decode_entities(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    let mut rest = raw;
    while let Some(pos) = rest.find('&') {
        out.push_str(&rest[..pos]);
        let after = &rest[pos..];
        let Some(semi) = after.find(';') else {
            out.push_str(after);
            return out;
        };
        let entity = &after[1..semi];
        let decoded = match entity {
            "amp" => Some('&'),
            "lt" => Some('<'),
            "gt" => Some('>'),
            "quot" => Some('"'),
            "apos" => Some('\''),
            "nbsp" => Some(' '),
            _ => {
                if let Some(hex) = entity.strip_prefix("#x").or_else(|| entity.strip_prefix("#X")) {
                    u32::from_str_radix(hex, 16).ok().and_then(char::from_u32)
                } else if let Some(dec) = entity.strip_prefix('#') {
                    dec.parse::<u32>().ok().and_then(char::from_u32)
                } else {
                    None
                }
            }
        };
        if let Some(ch) = decoded {
            out.push(ch);
            rest = &after[semi + 1..];
        } else {
            out.push('&');
            rest = &after[1..];
        }
    }
    out.push_str(rest);
    out
}

fn xml_text(raw: &str) -> String {
    decode_entities(&strip_cdata(raw)).trim().to_string()
}

/// 找出所有 `<tag ...>inner</tag>`（也兼容自闭合），返回 (属性串, 内部文本)。
fn xml_tag_blocks(xml: &str, tag: &str) -> Vec<(String, String)> {
    let open = format!("<{tag}");
    let close = format!("</{tag}>");
    let bytes = xml.as_bytes();
    let mut out = Vec::new();
    let mut pos = 0usize;
    while let Some(rel) = xml[pos..].find(&open) {
        let start = pos + rel;
        let after = start + open.len();
        if let Some(&b) = bytes.get(after) {
            if !matches!(b, b'>' | b'/' | b' ' | b'\t' | b'\r' | b'\n') {
                pos = after;
                continue;
            }
        } else {
            break;
        }
        let Some(gt_rel) = xml[after..].find('>') else {
            break;
        };
        let gt = after + gt_rel;
        let attrs = xml[after..gt].trim().trim_end_matches('/').trim().to_string();
        if bytes.get(gt.wrapping_sub(1)) == Some(&b'/') {
            out.push((attrs, String::new()));
            pos = gt + 1;
            continue;
        }
        let body_start = gt + 1;
        let Some(end_rel) = xml[body_start..].find(&close) else {
            break;
        };
        let end = body_start + end_rel;
        out.push((attrs, xml[body_start..end].to_string()));
        pos = end + close.len();
    }
    out
}

fn xml_tag_value(block: &str, tag: &str) -> String {
    xml_tag_blocks(block, tag)
        .into_iter()
        .next()
        .map(|(_, inner)| xml_text(&inner))
        .unwrap_or_default()
}

fn xml_attr(attrs: &str, name: &str) -> String {
    // 匹配 name="value" 或 name='value'
    let mut rest = attrs;
    while let Some(pos) = rest.find(name) {
        let before_ok = pos == 0
            || matches!(rest.as_bytes()[pos - 1], b' ' | b'\t' | b'\r' | b'\n');
        let after = &rest[pos + name.len()..];
        let trimmed = after.trim_start();
        if before_ok && trimmed.starts_with('=') {
            let val = trimmed[1..].trim_start();
            let quote = val.chars().next().unwrap_or('"');
            if quote == '"' || quote == '\'' {
                let body = &val[1..];
                if let Some(end) = body.find(quote) {
                    return decode_entities(&body[..end]).trim().to_string();
                }
            }
        }
        rest = after;
    }
    String::new()
}

fn xml_categories(text: &str) -> Result<Vec<Category>, String> {
    let mut out = Vec::new();
    for (attrs, inner) in xml_tag_blocks(text, "ty") {
        let id = xml_attr(&attrs, "id");
        if id.is_empty() {
            continue;
        }
        let name = xml_text(&inner);
        if !name.is_empty() {
            out.push(Category { id, name });
        }
    }
    Ok(out)
}

fn xml_parse_item(block: &str, source_id: &str, source_name: &str) -> Option<VodItem> {
    let id = xml_tag_value(block, "id");
    let title = xml_tag_value(block, "name");
    if id.trim().is_empty() || title.trim().is_empty() {
        return None;
    }
    let jopt = |tag: &str| {
        let v = xml_tag_value(block, tag);
        if v.trim().is_empty() { None } else { Some(v) }
    };
    let score = xml_tag_value(block, "score")
        .parse::<f64>()
        .or_else(|_| xml_tag_value(block, "vod_score").parse::<f64>())
        .unwrap_or(0.0);
    Some(VodItem {
        id,
        source_id: source_id.to_string(),
        source_name: source_name.to_string(),
        title,
        cover: jopt("pic"),
        category: jopt("type"),
        year: jopt("year"),
        area: jopt("area"),
        remarks: jopt("note").or_else(|| jopt("state")),
        score,
        actors: jopt("actor"),
        director: jopt("director"),
        description: jopt("des").map(|s| strip_html(&s)),
    })
}

fn xml_items(text: &str, source_id: &str, source_name: &str) -> Vec<VodItem> {
    xml_tag_blocks(text, "video")
        .into_iter()
        .filter_map(|(_, inner)| xml_parse_item(&inner, source_id, source_name))
        .collect()
}

fn parse_play_blocks(blocks: Vec<(String, String)>) -> Vec<PlayLine> {
    let mut lines = Vec::new();
    for (i, (name, body)) in blocks.into_iter().enumerate() {
        let line_name = if name.trim().is_empty() {
            format!("线路{}", i + 1)
        } else {
            name.trim().to_string()
        };
        let mut episodes = Vec::new();
        for ep in body.split('#') {
            let ep = ep.trim();
            if ep.is_empty() {
                continue;
            }
            if let Some(pos) = ep.find('$') {
                let ep_name = ep[..pos].trim();
                let url = ep[pos + 1..].trim();
                if url.is_empty() {
                    continue;
                }
                episodes.push(Episode {
                    name: if ep_name.is_empty() {
                        format!("第{}集", episodes.len() + 1)
                    } else {
                        ep_name.to_string()
                    },
                    url: url.to_string(),
                });
            } else if ep.starts_with("http") {
                episodes.push(Episode {
                    name: format!("第{}集", episodes.len() + 1),
                    url: ep.to_string(),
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
    lines
}

fn xml_detail(
    text: &str,
    source_id: &str,
    source_name: &str,
) -> Result<(VodItem, Vec<PlayLine>), String> {
    let blocks = xml_tag_blocks(text, "video");
    let block = blocks
        .first()
        .map(|(_, inner)| inner.as_str())
        .ok_or("未找到影片详情")?;
    let item = xml_parse_item(block, source_id, source_name).ok_or("详情数据缺少影片 ID")?;
    let mut lines = Vec::new();
    for (_, dl_inner) in xml_tag_blocks(block, "dl") {
        let dd = xml_tag_blocks(&dl_inner, "dd")
            .into_iter()
            .map(|(attrs, inner)| (xml_attr(&attrs, "flag"), xml_text(&inner)))
            .collect();
        lines.extend(parse_play_blocks(dd));
    }
    Ok((item, lines))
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
    let text = fetch_text(api, "ac=list", http)?;
    if is_xml_text(&text) {
        return xml_categories(&text);
    }
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    let root: Value = serde_json::from_str(trimmed).map_err(|e| format!("JSON 解析失败：{e}"))?;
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
    let text = fetch_text(api, &query, http)?;
    if is_xml_text(&text) {
        return Ok(xml_items(&text, source_id, source_name));
    }
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    let root: Value = serde_json::from_str(trimmed).map_err(|e| format!("JSON 解析失败：{e}"))?;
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
    let text = fetch_text(api, &query, http)?;
    if is_xml_text(&text) {
        return Ok(xml_items(&text, source_id, source_name));
    }
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    let root: Value = serde_json::from_str(trimmed).map_err(|e| format!("JSON 解析失败：{e}"))?;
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
    let text = fetch_text(api, &query, http)?;
    if is_xml_text(&text) {
        return xml_detail(&text, source_id, source_name);
    }
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    let root: Value = serde_json::from_str(trimmed).map_err(|e| format!("JSON 解析失败：{e}"))?;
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
        let parsed = parse_play_blocks(vec![(line_name.clone(), block.to_string())]);
        if let Some(line) = parsed.into_iter().next() {
            lines.push(line);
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
        return Err("该集是磁力链接，由宿主 BT 引擎（Windows MonoTorrent / Android 迅雷）处理".to_string());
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
