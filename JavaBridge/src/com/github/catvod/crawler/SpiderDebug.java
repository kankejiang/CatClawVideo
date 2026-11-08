package com.github.catvod.crawler;

/** TVBox SpiderDebug 日志 stub。 */
public class SpiderDebug {
    /**
     * 异常日志：**打出完整栈**（2026-11-08）。原来只打 toString，
     * 壳把「反射拿不到 Method」这类信息全吞在一句 NPE 里，排障时看不到是谁、调了什么。
     */
    public static void log(Throwable t) {
        System.err.println("[SpiderDebug] " + t);
        try { t.printStackTrace(); } catch (Throwable ignored) { }
    }
    public static void log(String msg) {
        System.err.println("[SpiderDebug] " + msg);
        // 关键诊断（2026-11-08）：壳把异常吞成一句话，栈信息全丢。
        // 这里在日志点补打**当前调用栈**，能直接看到是谁吞的、从哪调来的。
        if (msg != null && msg.contains("install failed")) {
            try { new Throwable("[SpiderDebug 调用栈]").printStackTrace(); } catch (Throwable ignored) { }
        }
    }
}
