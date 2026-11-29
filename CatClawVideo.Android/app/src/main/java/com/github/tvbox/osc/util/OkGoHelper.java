package com.github.tvbox.osc.util;

import okhttp3.OkHttpClient;

/** TVBox 兼容：JS 运行时统一复用宿主 OkHttp 客户端（带 Cookie / UA）。 */
public class OkGoHelper {

    public static OkHttpClient getDefaultClient() {
        return com.github.catvod.crawler.Spider.client();
    }
}
