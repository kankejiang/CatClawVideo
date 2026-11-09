package bridge;

import java.lang.reflect.Field;

/**
 * VM 探针：把壳的会话对象原样打印出来。
 *
 * <p>用法：<code>-Dcatclaw.vmreg=17452:bridge.VmProbe#q</code></p>
 *
 * <p>为什么需要它：hostEntry 的唯一返回值来自 <code>VM.n(17452, 会话)</code>，
 * 而 17452 在 NP 加固后解析不出来。把探针塞进这条缓存，就能看到壳到底把什么
 * 会话对象传进来、里面装着哪个操作名和哪些参数 —— 这比继续猜“17452 是哪个方法”有用。</p>
 */
public final class VmProbe {

    private VmProbe() { }

    /** 签名必须与壳期望的 (Object)String 一致。 */
    public static String q(Object session) {
        System.err.println("[vmprobe] ==== 会话对象 ====");
        dump(session, 0);
        return null;
    }

    private static void dump(Object o, int depth) {
        if (o == null) { System.err.println("[vmprobe]   null"); return; }
        if (depth > 3) { System.err.println("[vmprobe]   …(更深略)"); return; }
        String pad = "  ".repeat(depth + 1);
        System.err.println("[vmprobe] " + pad + "类型: " + o.getClass().getName());
        for (Field f : o.getClass().getDeclaredFields()) {
            try {
                f.setAccessible(true);
                Object v = f.get(o);
                String s = String.valueOf(v);
                if (s.length() > 160) s = s.substring(0, 160) + "…";
                System.err.println("[vmprobe] " + pad + f.getName() + " (" + f.getType().getSimpleName() + ") = " + s);
            } catch (Throwable t) {
                System.err.println("[vmprobe] " + pad + f.getName() + " = <读不到: " + t + ">");
            }
        }
    }
}
