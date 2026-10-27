package com.github.catvod;

import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URL;
import java.util.ArrayList;
import java.util.List;

/**
 * 宿主本地代理（站点 jar 通过反射找这个类）。
 *
 * <p>为什么要它：Wogg 这类站点 jar 里的 com.github.catvod.spider.Proxy 是反射桥 ——
 * init() 里 Class.forName("com.github.catvod.Proxy").getMethod("getPort") / ("getUrl", boolean)。
 * 宿主（TVBox）提供这个类，端口就是宿主内建 HTTP 代理的端口。我们的桥之前没有它 → 端口 0 →
 * 站点拼出 http://127.0.0.1:0/proxy?… → 健康检查永远失败 → playerContent 只回
 * {"msg":"本地播放代理正在准备，请稍后重试"}（云盘线路全灭）。2026-10-27 实测确认。
 *
 * <p>实现：桥进程内起 HTTP 服务，把请求原样转发给宿主 Windows 侧的 SpiderProxyServer
 * （模拟器里 10.0.2.2 = 宿主回环，端口 9978）。宿主再把 127.0.0.1:&lt;本端口&gt; adb forward 回来。
 */
public final class Proxy {

    private static final int PREFERRED_PORT = 9978;
    private static final String HOST_PROXY = "http://10.0.2.2:9978/proxy";

    private static volatile int port = 0;
    private static volatile boolean started = false;
    private static ServerSocket server = null;

    private Proxy() { }

    public static synchronized int getPort() {
        startIfNeeded();
        return port;
    }

    public static String getUrl(boolean local) {
        int p = getPort();
        return p <= 0 ? "" : "http://127.0.0.1:" + p;
    }

    public static String getUrl() {
        return getUrl(true);
    }

    public static synchronized void init() {
        startIfNeeded();
    }

    public static boolean isRunning() {
        return started && port > 0;
    }

    public static synchronized void shutdown() {
        try { if (server != null) server.close(); } catch (Throwable ignored) { }
        server = null;
        started = false;
        port = 0;
    }

    private static void startIfNeeded() {
        if (started && port > 0) return;
        try {
            ServerSocket ss;
            try {
                ss = new ServerSocket(PREFERRED_PORT, 64, InetAddress.getByName("127.0.0.1"));
            } catch (Throwable busy) {
                ss = new ServerSocket(0, 64, InetAddress.getByName("127.0.0.1"));
            }
            server = ss;
            port = ss.getLocalPort();
            started = true;
            final ServerSocket listen = ss;
            Thread t = new Thread(new Runnable() {
                @Override public void run() {
                    while (true) {
                        try {
                            Socket socket = listen.accept();
                            handle(socket);
                            try { socket.close(); } catch (Throwable ignored) { }
                        } catch (Throwable ignored) {
                        }
                    }
                }
            }, "catclaw-local-proxy");
            t.setDaemon(true);
            t.start();
        } catch (Throwable e) {
            server = null;
            started = false;
            port = 0;
        }
    }

    /** 把请求原样转发给宿主 Windows 侧代理（10.0.2.2:9978），之后**双向裸管道**搬运字节。
     *  <para>为什么用裸 socket 而不是 HttpURLConnection：宿主代理对取流请求回的是 206 + 持续
     *  推送的媒体流（几百 MB），任何"先读完再回写"的实现都会卡死；裸管道既能流式转发，
     *  Range/分块头也能原样带过去。</para> */
    private static void handle(Socket client) {
        Socket upstream = null;
        try {
            client.setSoTimeout(30000);
            InputStream cin = client.getInputStream();

            // 读请求头（直到空行），原始字节保留下来改写首行路径
            java.io.ByteArrayOutputStream headBuf = new java.io.ByteArrayOutputStream();
            StringBuilder sb = new StringBuilder();
            String requestLine = null;
            while (true) {
                int c = cin.read();
                if (c < 0) return;
                headBuf.write(c);
                if (c == '\n') {
                    String line = sb.toString();
                    sb.setLength(0);
                    if (requestLine == null) requestLine = line.trim();
                    if (line.trim().isEmpty()) break;
                } else {
                    sb.append((char) c);
                }
            }
            String[] parts = (requestLine == null ? "" : requestLine).split(" ");
            if (parts.length < 2) return;
            String method = parts[0];
            String pathAndQuery = parts[1];
            String query = "";
            int q = pathAndQuery.indexOf('?');
            if (q >= 0) query = pathAndQuery.substring(q + 1);
            String targetPath = "/proxy" + (query.isEmpty() ? "" : "?" + query);

            upstream = new Socket();
            upstream.connect(new java.net.InetSocketAddress("10.0.2.2", 9978), 8000);
            upstream.setSoTimeout(60000);
            OutputStream uout = upstream.getOutputStream();

            // 用改写后的路径重建请求行，其余头逐行原样转发（去掉 Host/Connection）
            StringBuilder out = new StringBuilder();
            out.append(method).append(' ').append(targetPath).append(" HTTP/1.1\r\n");
            for (String h : headBuf.toString("UTF-8").split("\r?\n")) {
                if (h.isEmpty()) continue;
                if (h.startsWith(method + " ")) continue;   // 首行已换
                String lower = h.toLowerCase();
                if (lower.startsWith("host:") || lower.startsWith("connection:")) continue;
                out.append(h).append("\r\n");
            }
            out.append("Connection: close\r\n\r\n");
            uout.write(out.toString().getBytes("UTF-8"));
            uout.flush();

            final Socket upRef = upstream;
            Thread pump = new Thread(new Runnable() {
                @Override public void run() {
                    try {
                        InputStream uin = upRef.getInputStream();
                        OutputStream cout2 = client.getOutputStream();
                        byte[] buf = new byte[64 * 1024];
                        int n;
                        while ((n = uin.read(buf)) > 0) { cout2.write(buf, 0, n); cout2.flush(); }
                    } catch (Throwable ignored) { }
                }
            });
            pump.setDaemon(true);
            pump.start();
            // 客户端 → 上游（POST 体等）
            OutputStream cout = client.getOutputStream();
            uout.flush();
            try { pump.join(120000); } catch (Throwable ignored) { }
            try { cout.flush(); } catch (Throwable ignored) { }
        } catch (Throwable ignored) {
        } finally {
            try { if (upstream != null) upstream.close(); } catch (Throwable ignored) { }
        }
    }
}