package com.undcover.freedom.pyramid;

import com.catclaw.video.data.net.Http;

import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.InputStream;
import java.util.Iterator;
import java.util.Map;

import okhttp3.HttpUrl;
import okhttp3.MediaType;
import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.RequestBody;
import okhttp3.Response;

/**
 * Python 源的 HTTP 通道。
 *
 * <p>直接复用宿主的 OkHttp（和 TVBox 的 PythonHttp 目的一致：Python requests 的
 * TLS/网络指纹常被站点拒绝）。Python 侧通过 {@code from com.undcover.freedom.pyramid import PythonHttp}
 * 调 {@link #request}；{@link PythonLoader} 拉取插件/依赖时走 {@link #getString}、{@link #getStream}。</p>
 */
public final class PythonHttp {

    private static final MediaType JSON = MediaType.parse("application/json; charset=utf-8");

    private PythonHttp() {
    }

    private static OkHttpClient client() {
        return Http.INSTANCE.configClient();
    }

    public static String request(String method, String url, String headersJson, String body, boolean followRedirects) {
        JSONObject result = new JSONObject();
        try {
            Request.Builder builder = new Request.Builder().url(url);
            if (headersJson != null && !headersJson.isEmpty()) {
                JSONObject headers = new JSONObject(headersJson);
                Iterator<String> keys = headers.keys();
                while (keys.hasNext()) {
                    String key = keys.next();
                    builder.header(key, headers.optString(key));
                }
            }

            RequestBody requestBody = null;
            if (!"GET".equalsIgnoreCase(method) && !"HEAD".equalsIgnoreCase(method)) {
                requestBody = RequestBody.create(JSON, body == null ? "" : body);
            }
            Request request = builder.method(method, requestBody).build();
            OkHttpClient client = client();
            if (!followRedirects) {
                client = client.newBuilder().followRedirects(false).followSslRedirects(false).build();
            }
            try (Response response = client.newCall(request).execute()) {
                result.put("status_code", response.code());
                JSONObject responseHeaders = new JSONObject();
                for (String name : response.headers().names()) {
                    responseHeaders.put(name, response.header(name));
                }
                result.put("headers", responseHeaders);
                result.put("text", response.body() == null ? "" : response.body().string());
            }
        } catch (Throwable error) {
            result = new JSONObject();
            try {
                result.put("error", error.toString());
            } catch (Exception ignored) {
            }
        }
        return result.toString();
    }

    /** 插件/依赖脚本下载（文本）。 */
    public static String getString(String url, Map<String, String> headers) {
        try {
            Request request = buildRequest(url, null, headers);
            try (Response response = client().newCall(request).execute()) {
                return response.body() == null ? "" : response.body().string();
            }
        } catch (Throwable error) {
            return "";
        }
    }

    /** 插件/依赖脚本下载（流）。 */
    public static InputStream getStream(String url, Map<String, String> params, Map<String, String> headers) {
        try {
            Request request = buildRequest(url, params, headers);
            Response response = client().newCall(request).execute();
            if (response.body() == null) {
                response.close();
                return new ByteArrayInputStream(new byte[0]);
            }
            return response.body().byteStream();
        } catch (Throwable error) {
            return new ByteArrayInputStream(new byte[0]);
        }
    }

    private static Request buildRequest(
        String url,
        Map<String, String> params,
        Map<String, String> headers
    ) {
        HttpUrl httpUrl = HttpUrl.parse(url);
        if (httpUrl != null && params != null && !params.isEmpty()) {
            HttpUrl.Builder builder = httpUrl.newBuilder();
            for (Map.Entry<String, String> entry : params.entrySet()) {
                builder.addQueryParameter(entry.getKey(), entry.getValue());
            }
            httpUrl = builder.build();
        }
        Request.Builder builder = new Request.Builder();
        if (httpUrl != null) {
            builder.url(httpUrl);
        } else {
            builder.url(url);
        }
        if (headers != null) {
            for (Map.Entry<String, String> entry : headers.entrySet()) {
                builder.addHeader(entry.getKey(), entry.getValue());
            }
        }
        return builder.build();
    }
}
