//! JSON 方法分发：FFI 只有一个入口 `call(method, args)`，内部按方法名路由。

use crate::http::{read_text, HttpClient};
use crate::models::{FavoriteEntry, HistoryEntry, PlayInfo, SourceRecord, VodItem};
use crate::player::{self, Player};
use crate::providers::{catclaw, maccms, tvbox};
use crate::store::{default_root, FavoritesStore, HistoryStore, SourceStore};
use serde_json::{json, Value};
use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::Mutex;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

struct CachedDoc {
    at: Instant,
    doc: catclaw::CatClawDoc,
}

pub struct AppState {
    pub root: PathBuf,
    http: HttpClient,
    sources: Mutex<SourceStore>,
    history: Mutex<HistoryStore>,
    favorites: Mutex<FavoritesStore>,
    cache: Mutex<HashMap<String, CachedDoc>>,
    player: Mutex<Option<Player>>,
}

impl AppState {
    pub fn new(root: Option<PathBuf>) -> Result<Self, String> {
        let root = root.unwrap_or_else(default_root);
        std::fs::create_dir_all(&root).map_err(|e| format!("创建数据目录失败：{e}"))?;
        let sources = SourceStore::load(&root);
        let history = HistoryStore::open(&root)?;
        let favorites = FavoritesStore::open(&root)?;
        Ok(Self {
            root,
            http: HttpClient::new()?,
            sources: Mutex::new(sources),
            history: Mutex::new(history),
            favorites: Mutex::new(favorites),
            cache: Mutex::new(HashMap::new()),
            player: Mutex::new(None),
        })
    }

    fn source(&self, id: &str) -> Result<SourceRecord, String> {
        let store = self.sources.lock().map_err(|_| "源列表忙".to_string())?;
        store
            .get(id)
            .cloned()
            .ok_or_else(|| format!("源不存在：{id}"))
    }

    fn load_catclaw(&self, source: &SourceRecord) -> Result<catclaw::CatClawDoc, String> {
        {
            let cache = self.cache.lock().map_err(|_| "缓存忙".to_string())?;
            if let Some(c) = cache.get(&source.location) {
                if c.at.elapsed() < Duration::from_secs(600) {
                    return Ok(c.doc.clone());
                }
            }
        }
        let doc = catclaw::load(&source.location, &self.http)?;
        let mut cache = self.cache.lock().map_err(|_| "缓存忙".to_string())?;
        cache.insert(
            source.location.clone(),
            CachedDoc {
                at: Instant::now(),
                doc: doc.clone(),
            },
        );
        Ok(doc)
    }
}

fn now_ts() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0)
}

fn s(args: &Value, key: &str) -> String {
    args.get(key)
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .trim()
        .to_string()
}

fn u(args: &Value, key: &str) -> usize {
    args.get(key)
        .and_then(|v| {
            v.as_u64()
                .map(|x| x as usize)
                .or_else(|| v.as_str().and_then(|x| x.parse().ok()))
        })
        .unwrap_or(0)
}

fn f(args: &Value, key: &str) -> f64 {
    args.get(key)
        .and_then(|v| {
            v.as_f64()
                .or_else(|| v.as_str().and_then(|x| x.parse().ok()))
        })
        .unwrap_or(0.0)
}

fn b(args: &Value, key: &str) -> bool {
    args.get(key).and_then(|v| v.as_bool()).unwrap_or(false)
}

fn trace_player(method: &str, phase: &str, args: &Value) {
    use std::io::Write;
    let path = std::env::temp_dir().join("catclaw-player-trace.log");
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(&path) {
        let brief: String = args.to_string();
        let ms = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_millis()).unwrap_or(0);
        let tid = std::thread::current().id();
        let _ = writeln!(f, "{ms} {:?} {method} {phase} {brief}", tid);
    }
}

pub fn call(state: &AppState, method: &str, args: &Value) -> Result<Value, String> {
    // 排障用：CATCLAW_PLAYER_TRACE=1 时把 player.* 调用起止写 %TEMP%\catclaw-player-trace.log
    let traced = method.starts_with("player.")
        && std::env::var_os("CATCLAW_PLAYER_TRACE").map(|v| v == "1").unwrap_or(false);
    if traced {
        trace_player(method, "BEGIN", args);
    }
    let r = call_inner(state, method, args);
    if traced {
        trace_player(method, "END", args);
    }
    r
}

fn call_inner(state: &AppState, method: &str, args: &Value) -> Result<Value, String> {
    match method {
        "app.info" => Ok(json!({
            "version": env!("CARGO_PKG_VERSION"),
            "root": state.root.to_string_lossy(),
            "mpv": player::available().is_ok(),
        })),

        "sources.list" => {
            let store = state.sources.lock().map_err(|_| "源列表忙".to_string())?;
            Ok(json!(store.items))
        }

        "sources.add" => add_source(state, args),

        "sources.remove" => {
            let id = s(args, "id");
            let mut store = state.sources.lock().map_err(|_| "源列表忙".to_string())?;
            let removed = store.remove(&id);
            store.save()?;
            Ok(json!({ "removed": removed }))
        }

        "home.get" => home(state, args),

        "category.items" => category_items(state, args),

        "search" => search(state, args),

        "detail.get" => detail(state, args),

        "play.resolve" => play_resolve(state, args),

        "history.save" => {
            let e = HistoryEntry {
                source_id: s(args, "sourceId"),
                item_id: s(args, "itemId"),
                title: s(args, "title"),
                cover: args.get("cover").and_then(|v| v.as_str()).map(str::to_string),
                line_index: u(args, "lineIndex"),
                episode_index: u(args, "episodeIndex"),
                episode_name: s(args, "episodeName"),
                position: f(args, "position"),
                duration: f(args, "duration"),
                updated_at: now_ts(),
            };
            let mut history = state.history.lock().map_err(|_| "历史库忙".to_string())?;
            history.save(&e)?;
            Ok(json!({ "saved": true }))
        }

        "history.list" => {
            let limit = u(args, "limit").max(1).min(200);
            let history = state.history.lock().map_err(|_| "历史库忙".to_string())?;
            Ok(json!(history.list(limit)))
        }

        "history.get" => {
            let source_id = s(args, "sourceId");
            let item_id = s(args, "itemId");
            let history = state.history.lock().map_err(|_| "历史库忙".to_string())?;
            Ok(json!(history.get(&source_id, &item_id)))
        }

        "history.remove" => {
            let source_id = s(args, "sourceId");
            let item_id = s(args, "itemId");
            let mut history = state.history.lock().map_err(|_| "历史库忙".to_string())?;
            let removed = history.remove(&source_id, &item_id)?;
            Ok(json!({ "removed": removed }))
        }

        "history.clear" => {
            let mut history = state.history.lock().map_err(|_| "历史库忙".to_string())?;
            history.clear()?;
            Ok(json!({ "cleared": true }))
        }

        "favorites.list" => {
            let limit = u(args, "limit");
            let store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
            Ok(json!(store.list(limit)))
        }

        "favorites.has" => {
            let source_id = s(args, "sourceId");
            let item_id = s(args, "itemId");
            let store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
            Ok(json!({ "has": store.contains(&source_id, &item_id) }))
        }

        "favorites.add" => favorites_add(state, args),

        "favorites.remove" => {
            let source_id = s(args, "sourceId");
            let item_id = s(args, "itemId");
            let mut store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
            let removed = store.remove(&source_id, &item_id)?;
            Ok(json!({ "removed": removed }))
        }

        // 详情页心形按钮：一次调用完成「有则删、无则加」，避免 UI 侧来回查。
        "favorites.toggle" => {
            let source_id = s(args, "sourceId");
            let item_id = s(args, "itemId");
            if source_id.is_empty() || item_id.is_empty() {
                return Err("收藏缺少 sourceId/itemId".to_string());
            }
            let mut store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
            if store.contains(&source_id, &item_id) {
                store.remove(&source_id, &item_id)?;
                Ok(json!({ "favorited": false }))
            } else {
                let entry = favorite_entry(args);
                store.add(&entry)?;
                Ok(json!({ "favorited": true }))
            }
        }

        "favorites.clear" => {
            let mut store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
            store.clear()?;
            Ok(json!({ "cleared": true }))
        }

        "player.available" => {
            player::available()?;
            Ok(json!({ "available": true }))
        }

        "player.create" => {
            let hwnd = args
                .get("hwnd")
                .and_then(|v| {
                    v.as_i64()
                        .or_else(|| v.as_str().and_then(|x| x.parse::<i64>().ok()))
                })
                .unwrap_or(0);
            // 先同步销毁旧实例再建新实例（全程持锁，避免并发 create/destroy 交叉）。
            // 旧顺序是「先 Player::new → 再 destroy 旧的」，会出现两个 mpv 同时初始化渲染链。
            let mut slot = state.player.lock().map_err(|_| "播放器忙".to_string())?;
            if let Some(old) = slot.take() {
                old.destroy();
            }
            let p = Player::new(hwnd as isize)?;
            *slot = Some(p);
            Ok(json!({ "created": true }))
        }

        "player.load" => with_player(state, |p| {
            let url = s(args, "url");
            let title = s(args, "title");
            let start = f(args, "start");
            let headers = args
                .get("headers")
                .and_then(|v| v.as_object())
                .map(|o| {
                    o.iter()
                        .filter_map(|(k, v)| v.as_str().map(|x| (k.clone(), x.to_string())))
                        .collect::<std::collections::BTreeMap<_, _>>()
                })
                .unwrap_or_default();
            p.load_with_start(&url, &headers, &title, start)?;
            Ok(json!({ "loaded": true, "start": start }))
        }),

        "player.state" => with_player(state, |p| Ok(p.state())),

        "player.pause" => with_player(state, |p| {
            p.set_paused(b(args, "paused"))?;
            Ok(json!({ "paused": b(args, "paused") }))
        }),

        "player.seek" => with_player(state, |p| {
            p.seek(f(args, "seconds"))?;
            Ok(json!({ "seeked": true }))
        }),

        "player.volume" => with_player(state, |p| {
            p.set_volume(f(args, "volume"))?;
            Ok(json!({ "volume": f(args, "volume") }))
        }),

        // 倍速 / 画面比例 / 音轨 / 字幕轨 / 字幕延迟与缩放：统一走属性写入。
        "player.set" => with_player(state, |p| {
            let name = s(args, "name");
            let value = scalar_text(args, "value");
            p.set(&name, &value)?;
            Ok(json!({ "name": name, "value": value }))
        }),

        // 一次写多个属性（画面比例要同时动 aspect-override 与 panscan，必须成组生效）。
        "player.set-many" => with_player(state, |p| {
            let mut applied = serde_json::Map::new();
            if let Some(Value::Object(props)) = args.get("props") {
                for (name, value) in props {
                    let text = match value {
                        Value::String(v) => v.clone(),
                        Value::Number(n) => n.to_string(),
                        Value::Bool(b) => (if *b { "yes" } else { "no" }).to_string(),
                        other => other.to_string(),
                    };
                    p.set(name, &text)?;
                    applied.insert(name.clone(), Value::String(text));
                }
            }
            Ok(Value::Object(applied))
        }),

        "player.tracks" => with_player(state, |p| Ok(p.tracks())),

        "player.sub-add" => with_player(state, |p| {
            let url = s(args, "url");
            let title = s(args, "title");
            let lang = s(args, "lang");
            let select = args.get("select").and_then(|v| v.as_bool()).unwrap_or(false);
            p.sub_add(&url, &title, select, &lang)?;
            Ok(json!({ "added": true, "url": url }))
        }),

        "player.osd" => with_player(state, |p| {
            let text = s(args, "text");
            let duration = u(args, "durationMs").max(500) as u64;
            p.osd(&text, duration)?;
            Ok(json!({ "shown": true }))
        }),

        "player.screenshot" => with_player(state, |p| {
            let path = s(args, "path");
            p.screenshot(&path)?;
            Ok(json!({ "path": path }))
        }),

        "player.sub-remove" => with_player(state, |p| {
            let id = args
                .get("id")
                .and_then(|v| {
                    v.as_i64()
                        .or_else(|| v.as_str().and_then(|x| x.parse::<i64>().ok()))
                })
                .unwrap_or(0);
            p.sub_remove(id)?;
            Ok(json!({ "removed": id }))
        }),

        "player.stop" => with_player(state, |p| {
            p.stop()?;
            Ok(json!({ "stopped": true }))
        }),

        "player.destroy" => {
            let mut slot = state.player.lock().map_err(|_| "播放器忙".to_string())?;
            if let Some(p) = slot.take() {
                p.destroy();
            }
            Ok(json!({ "destroyed": true }))
        }

        other => Err(format!("未知方法：{other}")),
    }
}

fn with_player<F>(state: &AppState, f: F) -> Result<Value, String>
where
    F: FnOnce(&Player) -> Result<Value, String>,
{
    let slot = state.player.lock().map_err(|_| "播放器忙".to_string())?;
    let p = slot.as_ref().ok_or("播放器尚未创建")?;
    f(p)
}

fn favorite_entry(args: &Value) -> FavoriteEntry {
    FavoriteEntry {
        source_id: s(args, "sourceId"),
        item_id: s(args, "itemId"),
        title: s(args, "title"),
        cover: args.get("cover").and_then(|v| v.as_str()).map(str::to_string),
        year: args.get("year").and_then(|v| v.as_str()).map(str::to_string),
        remarks: args.get("remarks").and_then(|v| v.as_str()).map(str::to_string),
        site_name: s(args, "siteName"),
        created_at: now_ts(),
    }
}

fn favorites_add(state: &AppState, args: &Value) -> Result<Value, String> {
    let entry = favorite_entry(args);
    if entry.source_id.is_empty() || entry.item_id.is_empty() {
        return Err("收藏缺少 sourceId/itemId".to_string());
    }
    let mut store = state.favorites.lock().map_err(|_| "收藏库忙".to_string())?;
    store.add(&entry)?;
    Ok(json!({ "added": true }))
}

/// 把 JSON 的标量（字符串/数字/布尔）转成 mpv 属性要的文本。
fn scalar_text(args: &Value, key: &str) -> String {
    match args.get(key) {
        Some(Value::String(v)) => v.clone(),
        Some(Value::Number(n)) => n.to_string(),
        Some(Value::Bool(b)) => (if *b { "yes" } else { "no" }).to_string(),
        Some(Value::Null) | None => String::new(),
        Some(other) => other.to_string(),
    }
}

fn new_source_id() -> String {
    let n = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0);
    format!("src-{n}")
}

fn add_source(state: &AppState, args: &Value) -> Result<Value, String> {
    let location = s(args, "location");
    if location.is_empty() {
        return Err("源地址为空".to_string());
    }
    let requested = s(args, "kind");
    let display_name = s(args, "name");

    let mut added: Vec<SourceRecord> = Vec::new();
    let mut skipped: Vec<Value> = Vec::new();

    let kind = if !requested.is_empty() && requested != "auto" {
        requested
    } else {
        detect_kind(state, &location)?
    };

    match kind.as_str() {
        "catclaw" => {
            let doc = catclaw::load(&location, &state.http)?;
            let name = if display_name.is_empty() {
                if doc.name.is_empty() {
                    "猫爪源".to_string()
                } else {
                    doc.name.clone()
                }
            } else {
                display_name
            };
            added.push(SourceRecord {
                id: new_source_id(),
                name,
                kind: "catclaw".to_string(),
                location,
                enabled: true,
                ..Default::default()
            });
        }
        "maccms" => {
            let name = if display_name.is_empty() {
                display_name_from_url(&location)
            } else {
                display_name
            };
            added.push(SourceRecord {
                id: new_source_id(),
                name,
                kind: "maccms".to_string(),
                location,
                enabled: true,
                ..Default::default()
            });
        }
        "tvbox" => {
            let text = read_text(&location, &state.http)?;
            let cfg = tvbox::parse(&text)?;
            let base = cfg.name.unwrap_or_else(|| "TVBox 订阅".to_string());
            for site in cfg.sites {
                let name = if site.name.is_empty() {
                    site.key.clone()
                } else {
                    site.name.clone()
                };
                if site.site_type == 3 {
                    skipped.push(json!({ "name": name, "reason": "爬虫站点（type=3），由宿主运行时处理" }));
                    continue;
                }
                if !site.api.starts_with("http") {
                    skipped.push(json!({ "name": name, "reason": "站点 API 不是 http 地址" }));
                    continue;
                }
                added.push(SourceRecord {
                    id: new_source_id(),
                    name: format!("{base} · {name}"),
                    kind: "maccms".to_string(),
                    location: site.api.clone(),
                    enabled: true,
                    site_key: Some(site.key.clone()),
                    api: Some(site.api.clone()),
                    site_type: Some(site.site_type),
                    ext: site.ext.clone(),
                    jar: site.jar.clone(),
                    player_url: if site.player_url.is_empty() {
                        None
                    } else {
                        Some(site.player_url.clone())
                    },
                    searchable: site.searchable,
                    filterable: site.filterable,
                    categories: site.categories.clone(),
                });
            }
        }
        other => return Err(format!("不支持的源类型：{other}")),
    }

    if added.is_empty() {
        return Ok(json!({ "added": [], "skipped": skipped }));
    }

    let mut store = state.sources.lock().map_err(|_| "源列表忙".to_string())?;
    store.items.retain(|x| x.location != added[0].location || x.kind != added[0].kind);
    store.items.extend(added.iter().cloned());
    store.save()?;
    Ok(json!({ "added": added, "skipped": skipped }))
}

fn detect_kind(state: &AppState, location: &str) -> Result<String, String> {
    let lower = location.to_lowercase();
    if lower.contains("api.php") || lower.contains("provide/vod") {
        return Ok("maccms".to_string());
    }
    let text = read_text(location, &state.http)?;
    let trimmed = text.trim_start_matches('\u{feff}').trim_start();
    if let Ok(v) = serde_json::from_str::<Value>(trimmed) {
        if v.get("magic")
            .and_then(|m| m.as_str())
            .map(|m| m.eq_ignore_ascii_case("catclaw-source"))
            .unwrap_or(false)
        {
            return Ok("catclaw".to_string());
        }
        if v.get("sites").and_then(|x| x.as_array()).is_some() {
            return Ok("tvbox".to_string());
        }
        if v.get("class").is_some() || v.get("list").is_some() {
            return Ok("maccms".to_string());
        }
    }
    if lower.ends_with(".json") {
        return Err("无法识别的 JSON 源格式（既不是猫爪源也不是 TVBox 订阅）".to_string());
    }
    if lower.starts_with("http") {
        return Ok("maccms".to_string());
    }
    Err("无法识别源类型，请手动选择".to_string())
}

fn display_name_from_url(url: &str) -> String {
    url.split("//")
        .nth(1)
        .and_then(|rest| rest.split('/').next())
        .filter(|h| !h.is_empty())
        .map(|h| h.to_string())
        .unwrap_or_else(|| "MacCMS 源".to_string())
}

fn home(state: &AppState, args: &Value) -> Result<Value, String> {
    let source = state.source(&s(args, "sourceId"))?;
    let page = 1usize;
    match source.kind.as_str() {
        "catclaw" => {
            let doc = state.load_catclaw(&source)?;
            let cats = catclaw::categories(&doc);
            let active = cats.first().map(|c| c.id.clone()).unwrap_or_default();
            let items = catclaw::items_page(&doc, &source.id, &active, page);
            Ok(json!({
                "source": source,
                "categories": cats,
                "activeCategoryId": active,
                "items": items,
            }))
        }
        "maccms" => {
            let cats = maccms::categories(&source.location, &state.http)?;
            let active = cats.first().map(|c| c.id.clone()).unwrap_or_default();
            let items = maccms::items(
                &source.location,
                &source.id,
                &source.name,
                &active,
                page,
                &state.http,
            )?;
            Ok(json!({
                "source": source,
                "categories": cats,
                "activeCategoryId": active,
                "items": items,
            }))
        }
        other => Err(format!("不支持的源类型：{other}")),
    }
}

fn category_items(state: &AppState, args: &Value) -> Result<Value, String> {
    let source = state.source(&s(args, "sourceId"))?;
    let category_id = s(args, "categoryId");
    let page = u(args, "page").max(1);
    let items: Vec<VodItem> = match source.kind.as_str() {
        "catclaw" => {
            let doc = state.load_catclaw(&source)?;
            catclaw::items_page(&doc, &source.id, &category_id, page)
        }
        "maccms" => maccms::items(
            &source.location,
            &source.id,
            &source.name,
            &category_id,
            page,
            &state.http,
        )?,
        other => return Err(format!("不支持的源类型：{other}")),
    };
    Ok(json!({ "items": items, "page": page }))
}

fn search(state: &AppState, args: &Value) -> Result<Value, String> {
    let keyword = s(args, "keyword");
    if keyword.is_empty() {
        return Ok(json!({ "items": [], "errors": [] }));
    }
    let sources: Vec<SourceRecord> = {
        let store = state.sources.lock().map_err(|_| "源列表忙".to_string())?;
        store.items.iter().filter(|s| s.enabled).cloned().collect()
    };
    let mut items = Vec::new();
    let mut errors = Vec::new();
    for source in sources {
        let result = match source.kind.as_str() {
            "catclaw" => state
                .load_catclaw(&source)
                .map(|doc| catclaw::search(&doc, &source.id, &keyword, 40)),
            "maccms" => maccms::search(
                &source.location,
                &source.id,
                &source.name,
                &keyword,
                &state.http,
            ),
            _ => continue,
        };
        match result {
            Ok(mut list) => items.append(&mut list),
            Err(e) => errors.push(json!({ "source": source.name, "message": e })),
        }
    }
    items.truncate(120);
    Ok(json!({ "items": items, "errors": errors }))
}

fn detail(state: &AppState, args: &Value) -> Result<Value, String> {
    let source = state.source(&s(args, "sourceId"))?;
    let item_id = s(args, "itemId");
    match source.kind.as_str() {
        "catclaw" => {
            let doc = state.load_catclaw(&source)?;
            let (item, lines) =
                catclaw::detail(&doc, &source.id, &item_id).ok_or("未找到影片详情")?;
            Ok(json!({ "item": item, "lines": lines, "source": source }))
        }
        "maccms" => {
            let (item, lines) =
                maccms::detail(&source.location, &source.id, &source.name, &item_id, &state.http)?;
            Ok(json!({ "item": item, "lines": lines, "source": source }))
        }
        other => Err(format!("不支持的源类型：{other}")),
    }
}

fn play_resolve(state: &AppState, args: &Value) -> Result<Value, String> {
    let source = state.source(&s(args, "sourceId"))?;
    let item_id = s(args, "itemId");
    let line = u(args, "lineIndex");
    let episode = u(args, "episodeIndex");
    let info: PlayInfo = match source.kind.as_str() {
        "catclaw" => {
            let doc = state.load_catclaw(&source)?;
            catclaw::resolve(&doc, &item_id, line, episode)?
        }
        "maccms" => maccms::resolve(
            &source.location,
            &source.id,
            &source.name,
            &item_id,
            line,
            episode,
            &state.http,
        )?,
        other => return Err(format!("不支持的源类型：{other}")),
    };
    Ok(json!(info))
}
