package com.github.catvod.crawler.js;

import android.content.Context;
import android.content.SharedPreferences;

import androidx.annotation.Keep;

import com.github.tvbox.osc.base.App;
import com.whl.quickjs.wrapper.Function;

/** JS `local` API：持久化到宿主 SharedPreferences。 */
public class local {

    private static SharedPreferences sp() {
        return App.getInstance().getSharedPreferences("catclaw_js_local", Context.MODE_PRIVATE);
    }

    private static String key(String str, String str2) {
        return "jsRuntime_" + str + "_" + str2;
    }

    @Keep
    @Function
    public void delete(String str, String str2) {
        try {
            sp().edit().remove(key(str, str2)).apply();
        } catch (Exception ignored) {
        }
    }

    @Keep
    @Function
    public String get(String str, String str2) {
        try {
            return sp().getString(key(str, str2), str2);
        } catch (Exception e) {
            sp().edit().remove(key(str, str2)).apply();
            return str2;
        }
    }

    @Keep
    @Function
    public void set(String str, String str2, String str3) {
        try {
            sp().edit().putString(key(str, str2), str3).apply();
        } catch (Exception ignored) {
        }
    }
}
