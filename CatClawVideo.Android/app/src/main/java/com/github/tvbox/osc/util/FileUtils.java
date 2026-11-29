package com.github.tvbox.osc.util;

import android.content.Context;

import com.github.catvod.crawler.js.JsSpider;
import com.github.tvbox.osc.base.App;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;

import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.Response;

/**
 * TVBox 兼容文件工具：只实现 JS 爬虫实际用到的模块加载 / 字节码缓存。
 */
public class FileUtils {

    private static final OkHttpClient HTTP = OkGoHelper.getDefaultClient();

    public static boolean isWeekAgo(File file) {
        long oneWeekMillis = 3L * 24 * 60 * 60 * 1000;
        return System.currentTimeMillis() - file.lastModified() > oneWeekMillis;
    }

    /** 加载 JS 模块：http(s) / assets:// / 内置 js/lib 名称。 */
    public static String loadModule(String name) {
        if (name == null || name.trim().isEmpty()) return null;
        try {
            if (name.contains("gbk.js")) name = "gbk.js";
            else if (name.contains("模板.js")) name = "模板.js";
            else if (name.contains("cat.js")) name = "cat.js";
            LOG.i("echo-loadModule " + name);

            if (name.startsWith("http://") || name.startsWith("https://")) {
                File cache = new File(App.getInstance().getCacheDir(),
                        "js_module_" + MD5.encode(name) + ".js");
                if (cache.exists() && cache.length() > 0 && !isWeekAgo(cache)) {
                    return read(cache);
                }
                String text = download(name);
                if (text != null && !text.isEmpty()) write(cache, text.getBytes(StandardCharsets.UTF_8));
                return text;
            }
            if (name.startsWith("assets://")) name = name.substring(9);
            else if (name.startsWith("file://") || name.startsWith("clan://")) {
                String path = name.replace("file:///", "").replace("file://", "")
                        .replace("clan://localhost/", "").replace("clan://", "");
                File local = new File(path);
                if (local.exists()) return read(local);
                return null;
            }
            if (!name.contains("/")) name = "js/lib/" + name;
            return readAsset(name);
        } catch (Throwable t) {
            LOG.i("echo-loadModule-error " + name + " " + t.getMessage());
            return null;
        }
    }

    /** JsSpider 的字节码缓存；找不到时它自己会重新编译。 */
    public static void setCacheByte(String name, byte[] data) {
        try {
            File file = new File(App.getInstance().getCacheDir(), "js_bytecode_" + name);
            FileOutputStream out = new FileOutputStream(file);
            out.write(data);
            out.close();
        } catch (Throwable ignored) {
        }
    }

    public static byte[] getCacheByte(String name) {
        try {
            File file = new File(App.getInstance().getCacheDir(), "js_bytecode_" + name);
            if (!file.exists()) return null;
            InputStream in = new FileInputStream(file);
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int len;
            while ((len = in.read(buffer)) > 0) out.write(buffer, 0, len);
            in.close();
            return out.toByteArray();
        } catch (Throwable t) {
            return null;
        }
    }

    private static String download(String url) throws Exception {
        Request request = new Request.Builder().url(url).build();
        Response response = HTTP.newCall(request).execute();
        try {
            if (!response.isSuccessful() || response.body() == null) return null;
            return response.body().string();
        } finally {
            response.close();
        }
    }

    private static String readAsset(String path) {
        try {
            InputStream in = App.getInstance().getAssets().open(path);
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int len;
            while ((len = in.read(buffer)) > 0) out.write(buffer, 0, len);
            in.close();
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        } catch (Throwable t) {
            return null;
        }
    }

    private static String read(File file) {
        try (InputStream in = new FileInputStream(file)) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int len;
            while ((len = in.read(buffer)) > 0) out.write(buffer, 0, len);
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        } catch (Throwable t) {
            return null;
        }
    }

    private static void write(File file, byte[] data) {
        try {
            File parent = file.getParentFile();
            if (parent != null) parent.mkdirs();
            FileOutputStream out = new FileOutputStream(file);
            out.write(data);
            out.close();
        } catch (Throwable ignored) {
        }
    }
}
