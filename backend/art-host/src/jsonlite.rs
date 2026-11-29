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

/// 应答里是否有 `"ok": true`（容忍任意空白）。
pub fn is_ok(line: &str) -> bool {
    let compact: String = line.chars().filter(|c| !c.is_whitespace()).collect();
    compact.contains("\"ok\":true")
}

/// 从应答行里取 `"id": <n>`；没有则 None。
pub fn line_id(line: &str) -> Option<u64> {
    let idx = line.find("\"id\"")?;
    let rest = &line[idx + 4..];
    let rest = rest.trim_start().strip_prefix(':')?;
    let digits: String = rest
        .trim_start()
        .chars()
        .take_while(|c| c.is_ascii_digit())
        .collect();
    digits.parse().ok()
}

/// 失败时给日志截断用的摘要（压掉换行、限长）。
pub fn snippet(s: &str, max: usize) -> String {
    let one_line: String = s.chars().map(|c| if c == '\n' { ' ' } else { c }).collect();
    let trimmed = one_line.trim();
    if trimmed.chars().count() <= max {
        trimmed.to_string()
    } else {
        let mut out: String = trimmed.chars().take(max).collect();
        out.push('…');
        out
    }
}
