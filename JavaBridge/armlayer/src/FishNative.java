package com.github.catvod.utils;

/*
 * armlayer 的 Java 侧门面（B+C 方案的 B 段接口）。
 *
 * 这个类会 **覆盖订阅 jar 里同名的 FishNative**（在 dex2jar 转换之后整类替换），
 * 目的：把原本 System.load(FishGuard-v8.so) + 48 个 native 调用，
 * 改成「起一个 qemu-user ARM 宿主进程，用行协议转发」。
 *
 * 协议（jnihost，见 JavaBridge/armlayer/src/jnihost.c）：
 *   子进程启动后先打 "READY methods=N"
 *   每次调用：发 "CALL <方法名> <hex参数>..." → 回 "BEGIN / <值行> / END"
 *   值行：I <int> / Z <0|1> / S <文本> / B <hex> / V ok
 * 参数一律 hex 编码 UTF-8，避免 JSON 里的空格把命令行拆碎。
 */
public final class FishNative {

    private static Process proc;
    private static java.io.BufferedReader in;
    private static java.io.Writer out;
    private static boolean started;

    private FishNative() { }

    /** 由宿主（桥）指定 ARM 宿主三元组：qemu 路径 / sysroot / so 路径。 */
    public static volatile String qemuPath;
    public static volatile String sysrootPath;
    public static volatile String soPath;
    /** 非 WSL 环境（Linux 直接跑）时置 false。 */
    public static volatile boolean useWsl = true;

    /** 与原生 System.load 同语义：登记 so 路径（真正启动推迟到第一次调用）。 */
    public static synchronized void load(String path) {
        soPath = path;
    }

    public static synchronized void loadAndRegister(String path) {
        soPath = path;
        // ★ 绝不能抛：壳的 InitOrigin.h 是
        //     FishNative.loadAndRegister(path); FishCrypto.a = true;
        //   我们一抛异常，壳就把"宿主就绪"标志留在 false，之后所有站点都回占位。
        try {
            ensure();
        } catch (Throwable t) {
            System.err.println("[armlayer] loadAndRegister 失败但不外抛（保住壳的就绪标志）: " + t);
        }
    }

    private static synchronized void ensure() {
        if (started) return;
        try {
            java.util.List<String> cmd = new java.util.ArrayList<>();
            String logPath = System.getProperty("armlayer.log", "");
            if (useWsl) {
                cmd.add("wsl");
                if (!logPath.isEmpty()) { cmd.add("env"); cmd.add("JNIHOST_LOG=" + logPath); }
            }
            cmd.add(qemuPath != null ? qemuPath : "qemu-aarch64-static");
            cmd.add("-L");
            cmd.add(sysrootPath != null ? sysrootPath : "/opt/catclaw/sysroot");
            cmd.add(toWslPath(hostBinary()));
            cmd.add(toWslPath(soPath));
            cmd.add("--init");
            if (!"false".equalsIgnoreCase(System.getProperty("armlayer.allow", "true"))) cmd.add("--allow");
            String st = System.getProperty("armlayer.status", "");
            if (!st.isEmpty()) {
                StringBuilder hx = new StringBuilder("--status=");
                for (byte bb : st.getBytes("UTF-8")) hx.append(String.format("%02x", bb & 0xff));
                cmd.add(hx.toString());
            }
            ProcessBuilder pb = new ProcessBuilder(cmd);
            pb.redirectErrorStream(false);
            java.io.File logFile = null;
            if (!logPath.isEmpty()) {
                String win = logPath;
                if (win.startsWith("/mnt/") && win.length() > 7 && win.charAt(6) == '/') {
                    char drive = win.charAt(5);
                    win = Character.toUpperCase(drive) + String.valueOf((char) 92) + win.substring(7).replace((char) 47, (char) 92);
                }
                logFile = new java.io.File(win);
                if (logFile.getParentFile() != null) logFile.getParentFile().mkdirs();
            }
            pb.redirectError(logFile != null ? ProcessBuilder.Redirect.appendTo(logFile)
                                             : ProcessBuilder.Redirect.DISCARD);
            System.err.println("[armlayer] 启动 " + String.join(" ", cmd));
            proc = pb.start();
            in = new java.io.BufferedReader(new java.io.InputStreamReader(proc.getInputStream(), "UTF-8"));
            out = new java.io.OutputStreamWriter(proc.getOutputStream(), "UTF-8");
            System.err.println("[armlayer] 等 READY…");
            // 壳在 RegisterNatives 阶段就会回调 Java（实测 getFilesDir），
            // 那行 CB 可能排在 READY 之前 —— 必须边读边处理，直到真正读到 READY。
            String ready;
            while ((ready = in.readLine()) != null) {
                System.err.println("[armlayer] 首行: " + ready);
                if (ready.startsWith("CB ")) {
                    System.err.println("[armlayer] 处理回调: " + ready);
                    ArmLayer.handleCb(ready, out);
                    System.err.println("[armlayer] 回调已回");
                    continue;
                }
                break;
            }
            System.err.println("[armlayer] READY 行 = " + ready);
            if (ready == null || !ready.startsWith("READY")) throw new IllegalStateException("armlayer 没就绪: " + ready);
            started = true;
        } catch (Throwable e) {
            System.err.println("[armlayer] 启动异常: " + e);
            throw new IllegalStateException("armlayer 启动失败: " + e, e);
        }
    }

    /** Windows 路径 → WSL 路径（D:\a\b → /mnt/d/a/b）；已是 / 开头就原样。 */
    private static String toWslPath(String win) {
        if (win == null) return null;
        if (win.startsWith("/")) return win;
        if (win.length() >= 2 && win.charAt(1) == ':' && Character.isLetter(win.charAt(0))) {
            StringBuilder sb = new StringBuilder("/mnt/");
            sb.append(Character.toLowerCase(win.charAt(0)));
            for (char c : win.substring(2).toCharArray()) sb.append(c == 0x5C ? '/' : c);
            return sb.toString();
        }
        return win;
    }

    private static String hostBinary() {
        String p = System.getProperty("armlayer.host");
        return p != null ? p : "/opt/catclaw/jnihost_arm64";
    }

    static {
        if (qemuPath == null) qemuPath = System.getProperty("armlayer.qemu", "qemu-aarch64-static");
        if (sysrootPath == null) sysrootPath = System.getProperty("armlayer.sysroot", "/opt/catclaw/sysroot");
        if (soPath == null) soPath = System.getProperty("armlayer.so");
        useWsl = !"false".equalsIgnoreCase(System.getProperty("armlayer.wsl", "true"));
    }

    private static synchronized String call(String method, String sig, String... hexArgs) {
        // 壳可能在 FishNative.load(path) 之前就来问（实测：置位静态标志后先调 nKilled）。
        // 此时 ARM 宿主还没起，按"未就绪"返回默认值，别抛异常打断壳的初始化。
        if (!started && soPath == null) {
            char r0 = sig.charAt(sig.indexOf(')') + 1);
            switch (r0) {
                case 'Z': return "Z 0";
                case 'I': case 'J': return "I 0";
                case 'V': return "V ok";
                case '[': return "B ";
                default: return "S ";
            }
        }
        ensure();
        try {
            StringBuilder sb = new StringBuilder("CALL ").append(method);
            for (String a : hexArgs) sb.append(' ').append(a == null ? "" : a);
            sb.append('\n');
            out.write(sb.toString());
            out.flush();
            while (true) {
                String line = in.readLine();
                if (line == null) throw new IllegalStateException("armlayer 进程已退出");
                if (line.startsWith("CB ")) {
                    // ARM 侧反过来要 Java 的东西（Context/File/prefs…）：交给 ArmLayer 执行并回一行
                    ArmLayer.handleCb(line, out);
                    continue;
                }
                if (line.equals("BEGIN")) continue;
                if (line.equals("END")) break;
                return line;
            }
            return "";
        } catch (Exception e) {
            throw new IllegalStateException("armlayer 调用失败 " + method + ": " + e, e);
        }
    }

    /** 原 jar 里的同名方法（load 内部校验 so 只读）；壳会反射调用，缺了就是 NPE */
    public static void requireReadOnly(java.io.File f) {
        if (f == null) return;
        try { f.setReadOnly(); } catch (Throwable ignored) { }
    }

    private static String hex(String s) {
        if (s == null) return "";
        try {
            StringBuilder sb = new StringBuilder();
            for (byte b : s.getBytes("UTF-8")) sb.append(String.format("%02x", b & 0xff));
            return sb.toString();
        } catch (Exception e) { return ""; }
    }

    public static int _guardConfig(String a0) {
        String r = call("_guardConfig", "(Ljava/lang/String;)I", hex(a0));
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static boolean _guardReady() {
        String r = call("_guardReady", "()Z");
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static String _honHonKeyId() {
        String r = call("_honHonKeyId", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static boolean _honHonReady() {
        String r = call("_honHonReady", "()Z");
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static String _honHonRoute() {
        String r = call("_honHonRoute", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static byte[] _honHonServerPublicKey() {
        String r = call("_honHonServerPublicKey", "()[B");
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] _honHonSign(byte[] a0) {
        String r = call("_honHonSign", "([B)[B", hexBytes(a0));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static int _kChk(String a0) {
        String r = call("_kChk", "(Ljava/lang/String;)I", hex(a0));
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static String _pan123ShareGetApi(String a0, String a1, String a2, String a3, int a4, int a5) {
        String r = call("_pan123ShareGetApi", "(Ljava/lang/String; Ljava/lang/String; Ljava/lang/String; Ljava/lang/String; I I)Ljava/lang/String;", hex(a0), hex(a1), hex(a2), hex(a3), String.valueOf(a4), String.valueOf(a5));
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static String _pan123UnlimitedUrl(String a0) {
        String r = call("_pan123UnlimitedUrl", "(Ljava/lang/String;)Ljava/lang/String;", hex(a0));
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static byte[] _secAesCbcDec(String a0, String a1, byte[] a2) {
        String r = call("_secAesCbcDec", "(Ljava/lang/String; Ljava/lang/String; [B)[B", hex(a0), hex(a1), hexBytes(a2));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] _secAesCbcEnc(String a0, String a1, byte[] a2) {
        String r = call("_secAesCbcEnc", "(Ljava/lang/String; Ljava/lang/String; [B)[B", hex(a0), hex(a1), hexBytes(a2));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] _secAesCbcEncJsonAccess(String a0, String a1, String a2, String a3, byte[] a4) {
        String r = call("_secAesCbcEncJsonAccess", "(Ljava/lang/String; Ljava/lang/String; Ljava/lang/String; Ljava/lang/String; [B)[B", hex(a0), hex(a1), hex(a2), hex(a3), hexBytes(a4));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static String _secText(String a0) {
        String r = call("_secText", "(Ljava/lang/String;)Ljava/lang/String;", hex(a0));
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static String _sv(int a0) {
        String r = call("_sv", "(I)Ljava/lang/String;", String.valueOf(a0));
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static byte[] aesDec(byte[] a0, byte[] a1, byte[] a2) {
        String r = call("aesDec", "([B [B [B)[B", hexBytes(a0), hexBytes(a1), hexBytes(a2));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] aesEnc(byte[] a0, byte[] a1, byte[] a2) {
        String r = call("aesEnc", "([B [B [B)[B", hexBytes(a0), hexBytes(a1), hexBytes(a2));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] cKey(String a0, String a1) {
        String r = call("cKey", "(Ljava/lang/String; Ljava/lang/String;)[B", hex(a0), hex(a1));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static String[] cfgUrls() {
        String r = call("cfgUrls", "()[Ljava/lang/String;");
        return null; // String[] 暂不支持
    }

    public static void checkAlive() {
        String r = call("checkAlive", "()V");
        return;
    }

    public static String defCfg() {
        String r = call("defCfg", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static byte[] extDe(String a0) {
        String r = call("extDe", "(Ljava/lang/String;)[B", hex(a0));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] extEn(String a0) {
        String r = call("extEn", "(Ljava/lang/String;)[B", hex(a0));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static int fishGoAbiVersion() {
        String r = call("fishGoAbiVersion", "()I");
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static long guardLease(int a0, String a1) {
        String r = call("guardLease", "(I Ljava/lang/String;)J", String.valueOf(a0), hex(a1));
        return r.startsWith("I ") ? Long.parseLong(r.substring(2).trim()) : 0L;
    }

    public static boolean guardUse(int a0, long a1, String a2) {
        String r = call("guardUse", "(I J Ljava/lang/String;)Z", String.valueOf(a0), String.valueOf(a1), hex(a2));
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static boolean hostAllowed() {
        String r = call("hostAllowed", "()Z");
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static int hostApply(String a0) {
        String r = call("hostApply", "(Ljava/lang/String;)I", hex(a0));
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static void hostExit(long a0) {
        String r = call("hostExit", "(J)V", String.valueOf(a0));
        return;
    }

    public static void hostInit(android.content.Context a0) {
        String r = call("hostInit", "(Landroid/content/Context;)V", String.valueOf(a0));
        return;
    }

    public static String hostStatus() {
        String r = call("hostStatus", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static void nExit() {
        String r = call("nExit", "()V");
        return;
    }

    public static boolean nKilled() {
        String r = call("nKilled", "()Z");
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static String popupAck(long a0) {
        String r = call("popupAck", "(J)Ljava/lang/String;", String.valueOf(a0));
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static long popupArm(String a0, String a1) {
        String r = call("popupArm", "(Ljava/lang/String; Ljava/lang/String;)J", hex(a0), hex(a1));
        return r.startsWith("I ") ? Long.parseLong(r.substring(2).trim()) : 0L;
    }

    public static void popupCheck() {
        String r = call("popupCheck", "()V");
        return;
    }

    public static boolean popupRequire(String a0, String a1, String a2) {
        String r = call("popupRequire", "(Ljava/lang/String; Ljava/lang/String; Ljava/lang/String;)Z", hex(a0), hex(a1), hex(a2));
        return r.startsWith("Z ") && r.substring(2).trim().equals("1");
    }

    public static void popupShown(long a0) {
        String r = call("popupShown", "(J)V", String.valueOf(a0));
        return;
    }

    public static void popupViolation(long a0) {
        String r = call("popupViolation", "(J)V", String.valueOf(a0));
        return;
    }

    public static String rPub() {
        String r = call("rPub", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static void register() {
        String r = call("register", "()V");
        return;
    }

    public static int spVer() {
        String r = call("spVer", "()I");
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static String ssKey() {
        String r = call("ssKey", "()Ljava/lang/String;");
        return r.startsWith("S ") ? r.substring(2) : null;
    }

    public static int startGo(int a0, String a1, String a2, byte[] a3) {
        String r = call("startGo", "(I Ljava/lang/String; Ljava/lang/String; [B)I", String.valueOf(a0), hex(a1), hex(a2), hexBytes(a3));
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static void stop() {
        String r = call("stop", "()V");
        return;
    }

    public static int svN() {
        String r = call("svN", "()I");
        return r.startsWith("I ") ? Integer.parseInt(r.substring(2).trim()) : 0;
    }

    public static byte[] urlDe(String a0) {
        String r = call("urlDe", "(Ljava/lang/String;)[B", hex(a0));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    public static byte[] urlEn(String a0) {
        String r = call("urlEn", "(Ljava/lang/String;)[B", hex(a0));
        return r.startsWith("B ") ? unhex(r.substring(2).trim()) : null;
    }

    private static String hexBytes(byte[] b) {
        if (b == null) return "";
        StringBuilder sb = new StringBuilder();
        for (byte x : b) sb.append(String.format("%02x", x & 0xff));
        return sb.toString();
    }

    private static byte[] unhex(String s) {
        if (s == null || s.isEmpty()) return new byte[0];
        int n = s.length() / 2;
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++)
            b[i] = (byte) Integer.parseInt(s.substring(i * 2, i * 2 + 2), 16);
        return b;
    }
}