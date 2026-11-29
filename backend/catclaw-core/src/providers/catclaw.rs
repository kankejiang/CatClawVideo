//! 猫爪源（CatClaw Source v1，静态整包）适配器。

use crate::http::{read_text, HttpClient};
use crate::models::{Category, Episode, PlayInfo, PlayLine, VodItem};
use serde::Deserialize;
use std::collections::BTreeMap;

const PAGE_SIZE: usize = 60;

#[derive(Debug, Clone, Deserialize, Default)]
pub struct CatClawDoc {
    #[serde(default)]
    pub magic: String,
    #[serde(default)]
    pub version: i32,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub categories: Vec<Category>,
    #[serde(default)]
    pub items: Vec<CatClawItem>,
}

#[derive(Debug, Clone, Deserialize, Default)]
pub struct CatClawItem {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub cover: Option<String>,
    #[serde(default)]
    pub category: Option<String>,
    #[serde(default)]
    pub year: Option<String>,
    #[serde(default)]
    pub area: Option<String>,
    #[serde(default)]
    pub remarks: Option<String>,
    #[serde(default)]
    pub score: f64,
    #[serde(default)]
    pub actors: Option<String>,
    #[serde(default)]
    pub director: Option<String>,
    #[serde(default)]
    pub description: Option<String>,
    #[serde(default)]
    pub sources: Vec<CatClawGroup>,
}

#[derive(Debug, Clone, Deserialize, Default)]
pub struct CatClawGroup {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub episodes: Vec<CatClawEpisode>,
}

#[derive(Debug, Clone, Deserialize, Default)]
pub struct CatClawEpisode {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub url: Option<String>,
    #[serde(default)]
    pub resolve: Option<String>,
    #[serde(default)]
    pub ua: Option<String>,
    #[serde(default)]
    pub referer: Option<String>,
}

pub fn load(location: &str, http: &HttpClient) -> Result<CatClawDoc, String> {
    let text = read_text(location, http)?;
    let mut doc: CatClawDoc =
        serde_json::from_str(&text).map_err(|e| format!("猫爪源 JSON 解析失败：{e}"))?;
    doc.magic = doc.magic.trim().to_string();
    if !doc.magic.eq_ignore_ascii_case("catclaw-source") {
        return Err(format!(
            "不是有效的猫爪源（magic={}），确认地址指向猫爪源文件",
            if doc.magic.is_empty() { "<空>" } else { &doc.magic }
        ));
    }
    if doc.version > 1 {
        return Err(format!(
            "猫爪源协议版本过高（v{} > v1），请更新应用",
            doc.version
        ));
    }
    Ok(doc)
}

pub fn to_item(doc_name: &str, source_id: &str, item: &CatClawItem) -> VodItem {
    VodItem {
        id: item.id.clone(),
        source_id: source_id.to_string(),
        source_name: doc_name.to_string(),
        title: item.title.clone(),
        cover: item.cover.clone(),
        category: item.category.clone(),
        year: item.year.clone(),
        area: item.area.clone(),
        remarks: item.remarks.clone(),
        score: item.score,
        actors: item.actors.clone(),
        director: item.director.clone(),
        description: item.description.clone(),
    }
}

pub fn categories(doc: &CatClawDoc) -> Vec<Category> {
    doc.categories
        .iter()
        .filter(|c| !c.id.is_empty())
        .cloned()
        .collect()
}

pub fn items_page(
    doc: &CatClawDoc,
    source_id: &str,
    category_id: &str,
    page: usize,
) -> Vec<VodItem> {
    let page = page.max(1);
    doc.items
        .iter()
        .filter(|i| category_id.is_empty() || i.category.as_deref() == Some(category_id))
        .skip((page - 1) * PAGE_SIZE)
        .take(PAGE_SIZE)
        .map(|i| to_item(&doc.name, source_id, i))
        .collect()
}

pub fn search(doc: &CatClawDoc, source_id: &str, keyword: &str, limit: usize) -> Vec<VodItem> {
    let kw = keyword.trim().to_lowercase();
    if kw.is_empty() {
        return Vec::new();
    }
    doc.items
        .iter()
        .filter(|i| i.title.to_lowercase().contains(&kw))
        .take(limit)
        .map(|i| to_item(&doc.name, source_id, i))
        .collect()
}

pub fn detail(doc: &CatClawDoc, source_id: &str, item_id: &str) -> Option<(VodItem, Vec<PlayLine>)> {
    let item = doc.items.iter().find(|i| i.id == item_id)?;
    let dto = to_item(&doc.name, source_id, item);
    let mut lines = Vec::new();
    for (idx, g) in item.sources.iter().enumerate() {
        let episodes: Vec<Episode> = g
            .episodes
            .iter()
            .filter(|e| {
                e.url.as_deref().map(|u| !u.is_empty()).unwrap_or(false)
                    || e.resolve.as_deref().map(|u| !u.is_empty()).unwrap_or(false)
            })
            .map(|e| Episode {
                name: if e.name.is_empty() {
                    format!("第{}集", idx + 1)
                } else {
                    e.name.clone()
                },
                url: e
                    .resolve
                    .as_deref()
                    .filter(|s| !s.is_empty())
                    .or(e.url.as_deref())
                    .unwrap_or("")
                    .to_string(),
            })
            .collect();
        if !episodes.is_empty() {
            lines.push(PlayLine {
                name: if g.name.is_empty() {
                    format!("线路{}", idx + 1)
                } else {
                    g.name.clone()
                },
                episodes,
            });
        }
    }
    Some((dto, lines))
}

pub fn resolve(
    doc: &CatClawDoc,
    item_id: &str,
    line_index: usize,
    episode_index: usize,
) -> Result<PlayInfo, String> {
    let item = doc.items.iter().find(|i| i.id == item_id).ok_or("影片不存在")?;
    let group = item.sources.get(line_index).ok_or("线路不存在")?;
    let ep = group.episodes.get(episode_index).ok_or("剧集不存在")?;
    let url = ep
        .resolve
        .as_deref()
        .filter(|s| !s.is_empty())
        .or(ep.url.as_deref())
        .ok_or("该集没有播放地址")?
        .to_string();

    let mut headers = BTreeMap::new();
    if let Some(ua) = ep.ua.as_deref().filter(|s| !s.is_empty()) {
        headers.insert("User-Agent".to_string(), ua.to_string());
    }
    if let Some(referer) = ep.referer.as_deref().filter(|s| !s.is_empty()) {
        headers.insert("Referer".to_string(), referer.to_string());
    }

    let mut note = None;
    if url.starts_with("http") && !url.contains(".m3u8") && !url.contains(".mp4") {
        note = Some("该地址疑似网页入口，当前版本尚未接入网页嗅探，可能无法直接播放".to_string());
    }

    Ok(PlayInfo {
        title: ep.name.clone(),
        url,
        headers,
        referer: ep.referer.clone(),
        user_agent: ep.ua.clone(),
        note,
    })
}
