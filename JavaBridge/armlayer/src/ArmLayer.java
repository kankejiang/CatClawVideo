package com.github.catvod.utils;

import java.io.Writer;
import java.lang.reflect.Method;
import java.util.HashMap;
import java.util.Map;

/**
 * ARM 层回调服务（B+C 方案里 "ARM → Java" 的那半条通道）。
 *
 * <p>壳是 ARM 代码，它通过 JNI 的 {@code CallObjectMethod} 反过来要 Java 侧的东西
 * （实测第一个就是 {@code Context.getFilesDir()}）。jnihost 把这类请求变成一行
 * {@code CB <javaId> <方法名+签名> [hex 参数...]}，这里执行完回一行结果。</p>
 *
 * <p>句柄表：Java 侧对象 → 正整数 id；{@code javaId=0} 代表 App 的 Context。</p>
 */
public final class ArmLayer {

    private ArmLayer() { }

    private static final Map<Integer, Object> HANDLES = new HashMap<>();
    private static int next = 1;
    private static android.content.Context ctx;

    private static synchronized int put(Object o) {
        int id = next++;
        HANDLES.put(id, o);
        return id;
    }

    private static synchronized Object get(int id) {
        if (id == 0) return context();
        return HANDLES.get(id);
    }

    /** 惰性造一个 Context 桩（桥的 android.* 桩实现，读写都落在 data 目录）。 */
    private static android.content.Context context() {
        if (ctx == null) {
            try {
                ctx = new android.app.Application();
            } catch (Throwable t) {
                ctx = new android.content.Context();
            }
        }
        return ctx;
    }

    public static void handleCb(String line, Writer out) throws Exception {
        String[] parts = line.split(" ");
        int javaId = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
        String sig = parts.length > 2 ? parts[2] : "";
        Object recv = get(javaId);
        String reply;
        try {
            reply = dispatch(recv, sig, parts.length > 3 ? parts : new String[0]);
        } catch (Throwable t) {
            System.err.println("[armlayer] 回调失败 " + sig + " : " + t);
            reply = "R N";
        }
        out.write(reply + "\n");
        out.flush();
    }

    private static String dispatch(Object recv, String sig, String[] all) throws Exception {
        int lp = sig.indexOf('(');
        String name = lp > 0 ? sig.substring(0, lp) : sig;
        String desc = lp > 0 ? sig.substring(lp) : "()";

        // 只有 0 参的先走通用反射；带参的按需特判
        if (desc.startsWith("()")) {
            if (recv == null) return "R N";
            Method m = findMethod(recv.getClass(), name);
            if (m == null) {
                System.err.println("[armlayer] 回调方法不存在 " + recv.getClass().getName() + "." + name);
                return "R N";
            }
            m.setAccessible(true);
            Object r = m.invoke(recv);
            return encode(r);
        }
        // getSharedPreferences(String,int) / getExternalFilesDir(String) 之类
        if (name.equals("getSharedPreferences") && all.length > 3) {
            String nm = unhex(all[3]);
            return "R O " + put(context().getSharedPreferences(nm, 0));
        }
        if (name.equals("getExternalFilesDir") && all.length > 3) {
            String type = all[3].isEmpty() ? null : unhex(all[3]);
            return "R O " + put(context().getExternalFilesDir(type));
        }
        System.err.println("[armlayer] 回调未支持 " + sig);
        return "R N";
    }

    private static Method findMethod(Class<?> c, String name) {
        for (Method m : c.getMethods()) {
            if (m.getName().equals(name) && m.getParameterCount() == 0) return m;
        }
        for (Method m : c.getDeclaredMethods()) {
            if (m.getName().equals(name) && m.getParameterCount() == 0) return m;
        }
        return null;
    }

    private static String encode(Object r) {
        if (r == null) return "R N";
        if (r instanceof String) return "R S " + hex((String) r);
        if (r instanceof Boolean) return "R Z " + (((Boolean) r) ? "1" : "0");
        if (r instanceof Integer) return "R I " + r;
        if (r instanceof Long) return "R I " + r;
        if (r instanceof byte[]) return "R B " + hexBytes((byte[]) r);
        return "R O " + put(r);
    }

    private static String hex(String s) {
        StringBuilder sb = new StringBuilder();
        try {
            for (byte b : s.getBytes("UTF-8")) sb.append(String.format("%02x", b & 0xff));
        } catch (Exception ignored) { }
        return sb.toString();
    }

    private static String hexBytes(byte[] b) {
        StringBuilder sb = new StringBuilder();
        for (byte x : b) sb.append(String.format("%02x", x & 0xff));
        return sb.toString();
    }

    private static String unhex(String h) {
        if (h == null || h.isEmpty()) return "";
        byte[] b = new byte[h.length() / 2];
        for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(h.substring(i * 2, i * 2 + 2), 16);
        try { return new String(b, "UTF-8"); } catch (Exception e) { return ""; }
    }
}
