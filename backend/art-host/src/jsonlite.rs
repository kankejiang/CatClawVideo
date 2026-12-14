//! 极简 JSON 辅助：只做「拼请求 / 判应答」，不引 serde。
//!
//! 桥协议是**一行一个 JSON**，宿主只需要判断 `ok` 与匹配 `id`，
//! 剖析整包收益不大（应答里可能带几 MB 的 `result`），所以这里刻意保持最小。

/// 把字符串转义成可放进 JSON 字符串字面量的形式。
pub fn escape(s: &str) -> String {
    let mut out = String::with_capacity(s.len() + 8);
    for c in s.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out
}

/// 应答里是否有顶层 `"ok": true`（容忍任意空白）。
///
/// <p>以前是 `line.chars().filter(!is_whitespace).collect::<String>()` 再
/// `contains("\"ok\":true")`：整个应答（detailContent 可达几 MB）被复制一遍。
/// 这里改成不分配内存的扫描，并且只在字符串外匹配 key（result 字段是转义
/// 后的字符串，里面出现 `"ok":true` 字样不会误判）。</p>
pub fn is_ok(line: &str) -> bool {
    let b = line.as_bytes();
    let mut i = 0;
    while i < b.len() {
        if b[i] != b'"' {
            i += 1;
            continue;
        }
        // 顶层 key 的位置（不在字符串内）
        if b[i..].starts_with(b"\"ok\"") {
            let mut j = i + 4;
            while j < b.len() && b[j].is_ascii_whitespace() {
                j += 1;
            }
            if j < b.len() && b[j] == b':' {
                j += 1;
                while j < b.len() && b[j].is_ascii_whitespace() {
                    j += 1;
                }
                if b[j..].starts_with(b"true") {
                    return true;
                }
            }
            i += 4;
            continue;
        }
        // 跳过整个 JSON 字符串（含转义），避免把字符串值里的 `"ok"` 当 key
        i += 1;
        while i < b.len() {
            match b[i] {
                b'\\' => i += 2,
                b'"' => {
                    i += 1;
                    break;
                }
                _ => i += 1,
            }
        }
    }
    false
}

/// 从应答行里取顶层 `"id": <n>`；没有则 None。
pub fn line_id(line: &str) -> Option<u64> {
    let b = line.as_bytes();
    let mut i = 0;
    while i < b.len() {
        if b[i] != b'"' {
            i += 1;
            continue;
        }
        if b[i..].starts_with(b"\"id\"") {
            let mut j = i + 4;
            while j < b.len() && b[j].is_ascii_whitespace() {
                j += 1;
            }
            if j >= b.len() || b[j] != b':' {
                i += 4;
                continue;
            }
            j += 1;
            while j < b.len() && b[j].is_ascii_whitespace() {
                j += 1;
            }
            let start = j;
            while j < b.len() && b[j].is_ascii_digit() {
                j += 1;
            }
            if j > start {
                return line[start..j].parse().ok();
            }
            return None;
        }
        // 跳过字符串值
        i += 1;
        while i < b.len() {
            match b[i] {
                b'\\' => i += 2,
                b'"' => {
                    i += 1;
                    break;
                }
                _ => i += 1,
            }
        }
    }
    None
}

/// 失败时给日志截断用的摘要（压掉换行、限长）。
pub fn snippet(s: &str, max: usize) -> String {
    let mut out = String::with_capacity(max.min(s.len()) + 8);
    let mut count = 0usize;
    let mut last_space = false;
    for c in s.trim().chars() {
        if c == '\n' || c == '\r' {
            if !last_space {
                out.push(' ');
                last_space = true;
                count += 1;
            }
            continue;
        }
        if count >= max {
            out.push('…');
            return out;
        }
        out.push(c);
        last_space = c == ' ';
        count += 1;
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn is_ok_tolerates_whitespace_and_strings() {
        assert!(is_ok("{\"id\":1,\"ok\":true}"));
        assert!(is_ok("{\"id\": 1, \"ok\" :  true }"));
        assert!(!is_ok("{\"id\":1,\"ok\":false}"));
        assert!(!is_ok("{\"result\":\"{\\\"ok\\\":true}\",\"ok\":false}"));
        assert!(!is_ok("{}"));
    }

    #[test]
    fn line_id_reads_top_level_id() {
        assert_eq!(line_id("{\"id\":42,\"ok\":true}"), Some(42));
        assert_eq!(line_id("{\"result\":\"x\",\"id\": 7 }"), Some(7));
        assert_eq!(line_id("{\"result\":\"{\\\"id\\\":9}\",\"id\":5}"), Some(5));
        assert_eq!(line_id("{\"ok\":true}"), None);
    }
}
