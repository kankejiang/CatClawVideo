package com.github.tvbox.osc.util;

/** TVBox 兼容字符串工具（HtmlParser 只用到判空）。 */
public class StringUtils {

    public static boolean isEmpty(CharSequence str) {
        return str == null || str.length() == 0;
    }

    public static boolean isNotEmpty(CharSequence str) {
        return !isEmpty(str);
    }

    public static boolean isEmpty(Object obj) {
        return obj == null || (obj instanceof CharSequence && isEmpty((CharSequence) obj));
    }

    public static boolean isNotEmpty(Object obj) {
        return !isEmpty(obj);
    }

    public static boolean isBlank(String text) {
        return text == null || text.trim().isEmpty();
    }
}
