package com.github.catvod;

import com.github.catvod.crawler.SpiderApi;

/** TVBox 兼容：JS 运行时拼本地代理地址（宿主 LocalProxyServer）。 */
public class Proxy {

    public static int getPort() {
        return SpiderApi.hostProxyPort;
    }

    public static String getUrl(boolean local) {
        // JS 爬虫与宿主同进程，统一走 127.0.0.1 即可
        return "http://127.0.0.1:" + getPort() + "/proxy";
    }
}
