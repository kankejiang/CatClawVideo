package com.github.catvod.crawler;

/** TVBox SpiderDebug 日志 stub。 */
public class SpiderDebug {
    /** 已经打过栈的消息文本（同类只打一次）。 */
    private static final java.util.Set<String> STACKED =
            java.util.Collections.newSetFromMap(new java.util.concurrent.ConcurrentHashMap<>());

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
        // 2026-11-11：守卫状态类日志也补栈——"boot guard pending" 是 VM 拼出来的字符串，
        // 静态搜不到，只能靠调用栈反查是谁在轮询。
        if (msg != null && (msg.contains("install failed") || msg.contains("pending") || msg.contains("guard"))) {
            try { new Throwable("[SpiderDebug 调用栈]").printStackTrace(); } catch (Throwable ignored) { }
        }
    }
}
