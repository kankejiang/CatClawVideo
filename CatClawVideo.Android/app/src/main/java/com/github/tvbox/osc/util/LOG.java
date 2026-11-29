package com.github.tvbox.osc.util;

import android.util.Log;

/** TVBox 兼容日志：JS 爬虫宿主代码统一走这里。 */
public class LOG {

    private static final String TAG = "SpiderLog";

    public static void i(String msg) {
        Log.i(TAG, msg == null ? "null" : msg);
    }

    public static void e(String msg) {
        Log.e(TAG, msg == null ? "null" : msg);
    }

    public static void longI(String prefix, String msg) {
        i(prefix + msg);
    }

    public static void longE(String prefix, String msg) {
        e(prefix + msg);
    }
}
