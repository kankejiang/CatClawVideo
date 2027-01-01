//! 源列表（JSON）与播放历史（JSON）的持久化。纯 Rust，无 C 依赖。

use crate::models::{FavoriteEntry, HistoryEntry, SourceRecord};
use std::fs;
use std::path::{Path, PathBuf};

pub fn default_root() -> PathBuf {
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        return PathBuf::from(local).join("CatClawVideo");
    }
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|x| x.to_path_buf()))
        .unwrap_or_else(|| PathBuf::from("."))
}

pub struct SourceStore {
    path: PathBuf,
    pub items: Vec<SourceRecord>,
}

impl SourceStore {
    pub fn load(root: &Path) -> Self {
        let path = root.join("sources.json");
        let items = fs::read_to_string(&path)
            .ok()
            .and_then(|text| serde_json::from_str::<Vec<SourceRecord>>(&text).ok())
            .unwrap_or_default();
        Self { path, items }
    }

    pub fn save(&self) -> Result<(), String> {
        if let Some(dir) = self.path.parent() {
            fs::create_dir_all(dir).map_err(|e| format!("创建数据目录失败：{e}"))?;
        }
        let text = serde_json::to_string_pretty(&self.items).map_err(|e| e.to_string())?;
        let tmp = self.path.with_extension("json.tmp");
        fs::write(&tmp, text).map_err(|e| format!("写源列表失败：{e}"))?;
        fs::rename(&tmp, &self.path).map_err(|e| format!("保存源列表失败：{e}"))
    }

    pub fn get(&self, id: &str) -> Option<&SourceRecord> {
        self.items.iter().find(|s| s.id == id)
    }

    pub fn remove(&mut self, id: &str) -> bool {
        let before = self.items.len();
        self.items.retain(|s| s.id != id);
        self.items.len() != before
    }
}

pub struct HistoryStore {
    path: PathBuf,
    items: Vec<HistoryEntry>,
}

impl HistoryStore {
    pub fn open(root: &Path) -> Result<Self, String> {
        fs::create_dir_all(root).map_err(|e| format!("创建数据目录失败：{e}"))?;
        let path = root.join("history.json");
        let mut items = fs::read_to_string(&path)
            .ok()
            .and_then(|text| serde_json::from_str::<Vec<HistoryEntry>>(&text).ok())
            .unwrap_or_default();
        items.sort_by(|a, b| b.updated_at.cmp(&a.updated_at));
        Ok(Self { path, items })
    }

    pub fn save(&mut self, e: &HistoryEntry) -> Result<(), String> {
        self.items
            .retain(|x| !(x.source_id == e.source_id && x.item_id == e.item_id));
        self.items.push(e.clone());
        self.items.sort_by(|a, b| b.updated_at.cmp(&a.updated_at));
        self.items.truncate(500);
        self.flush()
    }

    fn flush(&self) -> Result<(), String> {
        let text = serde_json::to_string_pretty(&self.items).map_err(|e| e.to_string())?;
        let tmp = self.path.with_extension("json.tmp");
        fs::write(&tmp, text).map_err(|e| format!("写历史失败：{e}"))?;
        fs::rename(&tmp, &self.path).map_err(|e| format!("保存历史失败：{e}"))
    }

    pub fn list(&self, limit: usize) -> Vec<HistoryEntry> {
        self.items.iter().take(limit).cloned().collect()
    }

    /// 精确取单条历史（播放续播用），避免每次拉全量列表。
    pub fn get(&self, source_id: &str, item_id: &str) -> Option<HistoryEntry> {
        self.items
            .iter()
            .find(|x| x.source_id == source_id && x.item_id == item_id)
            .cloned()
    }

    /// 删一条（「我的」页单条删除）。
    pub fn remove(&mut self, source_id: &str, item_id: &str) -> Result<bool, String> {
        let before = self.items.len();
        self.items
            .retain(|x| !(x.source_id == source_id && x.item_id == item_id));
        if self.items.len() == before {
            return Ok(false);
        }
        self.flush()?;
        Ok(true)
    }

    pub fn clear(&mut self) -> Result<(), String> {
        self.items.clear();
        self.flush()
    }
}

/// 收藏库（favorites.json）。读写方式与历史一致：整文件原子替换。
pub struct FavoritesStore {
    path: PathBuf,
    items: Vec<FavoriteEntry>,
}

impl FavoritesStore {
    pub fn open(root: &Path) -> Result<Self, String> {
        fs::create_dir_all(root).map_err(|e| format!("创建数据目录失败：{e}"))?;
        let path = root.join("favorites.json");
        let mut items = fs::read_to_string(&path)
            .ok()
            .and_then(|text| serde_json::from_str::<Vec<FavoriteEntry>>(&text).ok())
            .unwrap_or_default();
        items.sort_by(|a, b| b.created_at.cmp(&a.created_at));
        Ok(Self { path, items })
    }

    pub fn add(&mut self, e: &FavoriteEntry) -> Result<(), String> {
        self.items
            .retain(|x| !(x.source_id == e.source_id && x.item_id == e.item_id));
        self.items.push(e.clone());
        self.items.sort_by(|a, b| b.created_at.cmp(&a.created_at));
        self.items.truncate(500);
        self.flush()
    }

    pub fn remove(&mut self, source_id: &str, item_id: &str) -> Result<bool, String> {
        let before = self.items.len();
        self.items
            .retain(|x| !(x.source_id == source_id && x.item_id == item_id));
        if self.items.len() == before {
            return Ok(false);
        }
        self.flush()?;
        Ok(true)
    }

    pub fn contains(&self, source_id: &str, item_id: &str) -> bool {
        self.items
            .iter()
            .any(|x| x.source_id == source_id && x.item_id == item_id)
    }

    pub fn list(&self, limit: usize) -> Vec<FavoriteEntry> {
        self.items
            .iter()
            .take(if limit == 0 { usize::MAX } else { limit })
            .cloned()
            .collect()
    }

    pub fn clear(&mut self) -> Result<(), String> {
        self.items.clear();
        self.flush()
    }

    fn flush(&self) -> Result<(), String> {
        let text = serde_json::to_string_pretty(&self.items).map_err(|e| e.to_string())?;
        let tmp = self.path.with_extension("json.tmp");
        fs::write(&tmp, text).map_err(|e| format!("写收藏失败：{e}"))?;
        fs::rename(&tmp, &self.path).map_err(|e| format!("保存收藏失败：{e}"))
    }
}
