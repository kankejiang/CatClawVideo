package android.webkit;

import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Android {@code CookieManager} 的最简实现（2026-11-11 补）。
 *
 * <p><b>为什么需要</b>：壳里的站点常用 {@code CookieManager.getInstance().getCookie(url)}
 * 读登录态。桌面/桥环境原先**没有这个类**，调用会抛 {@code NoClassDefFoundError} 被壳吞掉，
 * 表现就是「站点要求浏览器验证 / Cookie 配置」这类卡片（Libvio 实测）。
 * 有了它，站点至少能读到我们放进去的 Cookie。</p>
 *
 * <p>存储是**进程内**的（按 host 分桶，后写覆盖先写）；持久化由宿主负责
 * （App 侧凭据库 → 桥 op {@code cookie} 注入）。</p>
 */
public class CookieManager {

    private static final CookieManager INSTANCE = new CookieManager();
    /** host → ("name=value; name2=value2") */
    private static final Map<String, String> STORE = new LinkedHashMap<>();

    public static CookieManager getInstance() { return INSTANCE; }

    private static String hostOf(String url) {
        try {
            java.net.URI u = java.net.URI.create(url);
            String h = u.getHost();
            return h == null ? url : h;
        } catch (Throwable t) { return url; }
    }

    /** 读某个 URL 的 Cookie 串；没有就是空串（Android 语义：null 表示没有）。 */
    public String getCookie(String url) {
        String h = hostOf(url);
        String v = STORE.get(h);
        if (v == null) v = STORE.get("*");
        // 诊断（2026-11-11）：站点是否真的来读 Cookie、读的是哪个 host。
        System.err.println("[cookie] getCookie " + h + " -> " + (v == null ? "(无)" : v.length() + " 字符"));
        return v == null ? null : v;
    }

    /** 写 Cookie（"a=1; b=2"）。 */
    public void setCookie(String url, String value) {
        String host = hostOf(url);
        if (value == null || value.isEmpty()) { STORE.remove(host); return; }
        STORE.put(host, value);
        java.net.CookieHandler h = java.net.CookieHandler.getDefault();
        try {
            if (h instanceof java.net.CookieManager cm && url != null) {
                cm.getCookieStore().add(java.net.URI.create(url), toHttpCookie(value));
            }
        } catch (Throwable ignored) { }
    }

    public void setCookie(String url, String value, Object callback) { setCookie(url, value); }
    public void flush() { }
    public boolean acceptCookie() { return true; }
    public void setAcceptCookie(boolean accept) { }
    public boolean acceptThirdPartyCookies(Object webview) { return true; }
    public void removeAllCookies(Object callback) { STORE.clear(); }
    public void removeSessionCookies(Object callback) { }
    public void setAcceptThirdPartyCookies(Object webview, boolean accept) { }

    /** 宿主注入用：直接给某个 host 或 "*" 放 Cookie。 */
    public static void putAll(String hostOrStar, String value) { STORE.put(hostOrStar, value); }

    private static java.net.HttpCookie toHttpCookie(String pair) {
        int i = pair.indexOf('=');
        String n = i > 0 ? pair.substring(0, i).trim() : "c";
        String v = i > 0 ? pair.substring(i + 1).trim() : pair;
        try { return new java.net.HttpCookie(n, v); } catch (Throwable t) { return new java.net.HttpCookie("c", v); }
    }
}
