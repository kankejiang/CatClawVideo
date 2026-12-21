package com.github.catvod.crawler;

/**
 * TVBox SpiderDebug 日志 stub。
 *
 * <p>2026-12-21：壳的后台轮询线程每 50ms 打一次（如 {{@code SpiderDebug.log("com.catclaw.video.MainActivity")}}），
 * 原样 println 会以几百行/秒刷 guest 串口；宿主日志链稍慢就反压 UART，把 guest 全线程卡死在
 * System.err 锁上（detailContent 超时 / 桥卡死 / 00:00 黑屏）。这里加简单限流：
 * 同一消息 2s 内只打一次、全局最多 30 行/秒；设 -Dcatclaw.stubLog=1 可关掉限流。</p>
 */
public class SpiderDebug {
    /** 已经打过栈的消息文本（同类只打一次）。 */
    private static final java.util.Set<String> STACKED =
            java.util.Collections.newSetFromMap(new java.util.concurrent.ConcurrentHashMap<>());

    private static final boolean STUB_LOG = "1".equals(System.getProperty("catclaw.stubLog"));
    private static final Object LOCK = new Object();
    private static final java.util.Map<String, Long> LAST = new java.util.HashMap<>();
    private static long windowStart;
    private static int windowCount;

    private static boolean allow(String key) {
        if (STUB_LOG) return true;
        long now = System.currentTimeMillis();
        synchronized (LOCK) {
            if (now - windowStart >= 1000L) {
                windowStart = now;
                windowCount = 0;
            }
            if (windowCount >= 30) return false;
            Long prev = LAST.get(key);
            if (prev != null && now - prev < 2000L) return false;
            if (LAST.size() > 512) LAST.clear();
            LAST.put(key, now);
            windowCount++;
            return true;
        }
    }

    /**
     * 异常日志：**打出完整栈**（2026-11-08）。原来只打 toString，
     * 壳把「反射拿不到 Method」这类信息全吞在一句 NPE 里，排障时看不到是谁、调了什么。
     */
    public static void log(Throwable t) {
        if (!allow("T:" + (t == null ? "null" : t.toString()))) return;
        System.err.println("[SpiderDebug] " + t);
        try { t.printStackTrace(); } catch (Throwable ignored) { }
    }

    public static void log(String msg) {
        if (!allow(msg == null ? "null" : msg)) return;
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
