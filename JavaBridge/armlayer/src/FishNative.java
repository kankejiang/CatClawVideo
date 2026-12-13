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

    /**
     * 传输方式（2026-11-13 新增）：
     *   "user"   —— 旧路：qemu-user 单进程，stdin/stdout 就是协议通道（要 WSL）
     *   "system" —— Windows 原生 qemu-system-aarch64.exe + mini guest，
     *               RPC 走第二块 pl011 串口（QEMU 侧 -serial tcp:...,server=on）。
     *               这条路不需要 WSL：qemu-system 在 Windows 上是原生支持的。
     */
    public static volatile String transport = "user";
    public static volatile String qemuSystemPath;
    public static volatile String kernelPath;
    public static volatile String initrdPath;
    /** 宿主要不要自己起 QEMU（已在对端跑就置 false，直接连端口）。 */
    public static volatile boolean spawnQemu = true;

    private static Process qemuProc;
    private static java.net.Socket rpcSock;

    /** 与原生 System.load 同语义：登记 so 路径（真正启动推迟到第一次调用）。 */
    public static synchronized void load(String path) {
        System.err.println("[armlayer] ★ load 被调用 path=[" + path + "]");
        soPath = path;
    }

    public static synchronized void loadAndRegister(String path) {
        System.err.println("[armlayer] ★ loadAndRegister 被调用 path=[" + path + "]");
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

    /**
     * 2026-11-20：壳传给 loadAndRegister 的 so 路径**可能是空的** ——
     * 实测新包走的是 InitOrigin.h() 的失败分支（b="empty so path"），
     * 于是 jnihost 收到空路径、根本没有 so 可 dlopen，所有 native 都不存在，
     * 加密 ext 的 g() 恒定失败（UnsatisfiedLinkError: FishNative.checkAlive）。
     *
     * p>壳自己会从 assets/ 读 FishGuard.md5 + FishGuard-v8.so（真机上 assets 来自 APK）。
     * 我们已经有 {@code android.content.res.AssetManager.setSourceJar(当前订阅 jar)}，
     * 所以这里**自己把 so 取出来落到磁盘**再交给 jnihost，不依赖壳是否传了路径。</p>
     */
    private static String resolveSoPath() {
        if (soPath != null && !soPath.trim().isEmpty()) return soPath;
        // 已经提过一次就直接复用
        String cached = System.getProperty("armlayer.soResolved", "");
        if (!cached.isEmpty() && new java.io.File(cached).isFile()) return cached;
        try {
            String jar = android.content.res.AssetManager.getSourceJar();
            if (jar == null || !new java.io.File(jar).isFile()) {
                System.err.println("[armlayer] ⚠ 无法取得 so：asset 源为空");
                return null;
            }
            java.util.zip.ZipFile z = new java.util.zip.ZipFile(jar);
            try {
                // 和壳一样：先读 md5 清单，再按 ABI 取 so
                String soEntry = null;
                for (String cand : new String[]{
                        "assets/FishGuard-v8.so", "assets/FishGuard-v7.so"}) {
                    if (z.getEntry(cand) != null) { soEntry = cand; break; }
                }
                if (soEntry == null) {
                    System.err.println("[armlayer] ⚠ jar 里没有 FishGuard so：" + jar);
                    return null;
                }
                java.io.File out = new java.io.File(System.getProperty("java.io.tmpdir"),
                        "fishguard-" + Math.abs((jar + soEntry).hashCode()) + ".so");
                if (!out.isFile() || out.length() == 0) {
                    java.io.InputStream in = z.getInputStream(z.getEntry(soEntry));
                    try (java.io.OutputStream os = new java.io.FileOutputStream(out)) {
                        byte[] buf = new byte[65536];
                        int n;
                        while ((n = in.read(buf)) > 0) os.write(buf, 0, n);
                    }
                    in.close();
                    System.err.println("[armlayer] 已从 assets 提取 " + soEntry
                            + " → " + out.getAbsolutePath() + "（" + out.length() + " B）");
                }
                System.setProperty("armlayer.soResolved", out.getAbsolutePath());
                return out.getAbsolutePath();
            } finally { z.close(); }
        } catch (Throwable t) {
            System.err.println("[armlayer] 提取 so 失败: " + t);
            return null;
        }
    }

    private static synchronized void ensure() {
        if (started) return;
        // 壳没给 so 路径时自己去 assets 里取（见 resolveSoPath 的注释）
        String resolved = resolveSoPath();
        if (resolved != null) soPath = resolved;
        if ("system".equalsIgnoreCase(transport)) {
            ensureSystem();
            return;
        }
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
        transport = System.getProperty("armlayer.transport", "user");
        if (qemuPath == null) qemuPath = System.getProperty("armlayer.qemu", "qemu-aarch64-static");
        if (sysrootPath == null) sysrootPath = System.getProperty("armlayer.sysroot", "/opt/catclaw/sysroot");
        if (soPath == null) soPath = System.getProperty("armlayer.so");
        useWsl = !"false".equalsIgnoreCase(System.getProperty("armlayer.wsl", "true"));
        // system 传输（Windows 原生、免 WSL）：三件套由宿主指定，缺一件就不许走这条路
        qemuSystemPath = System.getProperty("armlayer.qemuSystem", qemuSystemPath);
        kernelPath = System.getProperty("armlayer.kernel", kernelPath);
        initrdPath = System.getProperty("armlayer.initrd", initrdPath);
        spawnQemu = !"false".equalsIgnoreCase(System.getProperty("armlayer.spawnQemu", "true"));
        if ("system".equalsIgnoreCase(transport)
                && (qemuSystemPath == null || kernelPath == null || initrdPath == null)) {
            System.err.println("[armlayer] ⚠ system 传输缺件（qemuSystem/kernel/initrd），退回 user 传输");
            transport = "user";
        }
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
        // 2026-11-20 诊断：把每次 native 调用打到 stderr，用来回答
        // "g() 到底走不走 native"（不走 ⇒ 解密逻辑在 VM 里，走了 ⇒ 问题在 so）。
        if ("1".equals(System.getProperty("armlayer.calllog"))) {
            StringBuilder lg = new StringBuilder("[native] CALL ").append(method);
            for (String s0 : hexArgs) lg.append(' ').append(s0 == null ? "" : (s0.length() > 40 ? s0.substring(0, 40) + "…" : s0));
            System.err.println(lg);
        }
        String value = null;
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
                // ★★ 2026-11-21 修：**不能在这里 return** —— 会跳过后面的 END，
                //   END 留在缓冲区里，下一次调用就先读到它，后半段被当返回值 ⇒ **协议错位**。
                //   实测症状极具误导性：连调 spVer() 得到 20261109/0/20261109/0…（交替对错），
                //   defCfg() 永远 null —— 看起来像"so 没初始化"，其实是响应串位。
                if (value == null) value = line;
                continue;
            }
            return value == null ? "" : value;
        } catch (Exception e) {
            throw new IllegalStateException("armlayer 调用失败 " + method + ": " + e, e);
        }
    }

    /**
     * system 传输：起 qemu-system-aarch64.exe 跑 mini guest，通过第二块串口说协议。
     *
     * 协议字节流与 qemu-user 那条完全一样（jnihost 的 stdin/stdout 挂在 ttyAMA1 上），
     * 所以 call() 不用改 —— 只是 in/out 从 Process 管道换成 Socket 流。
     *
     * 两条实测约束：
     *   1) 不能用 -nographic：它会把显式 -serial 当成第一块，内核日志全跑进 RPC socket；
     *   2) server=on 表示 QEMU 监听、我们连过去；wait=off 表示没客户端也照常开机，
     *      早于连接写出的行会丢，所以必须先连再等。
     */
    private static void ensureSystem() {
        System.err.println("[armlayer] ★★ ensureSystem 进入 started=" + started
            + " qemuSystem=" + qemuSystemPath + " kernel=" + kernelPath + " initrd=" + initrdPath);
        System.err.flush();
        if (started) return;
        try {
            int port = pickFreePort();
            String ps = System.getProperty("armlayer.rpcPort", "");
            if (!ps.isEmpty()) port = Integer.parseInt(ps.trim());

            if (spawnQemu) {
                java.util.List<String> cmd = new java.util.ArrayList<>();
                cmd.add(qemuSystemPath);
                // ★ 必须带 user 模式网卡：壳（FishGuard so）要做版本/准入检查，
                //   defCfg() 里给的是 goUrl=https://6800.kstore.vip/go_version.json
                //   和 help=https://6800.kstore.vip/d.json —— 没有网就永远 hostApply=0、
                //   hostStatus=null，解壳走不完（merge.InitOrigin 不生成），
                //   表现就是所有 FishGuard 站点 detailContent 的 vod_play_url 恒为空。
                String dllDir = System.getProperty("armlayer.qemuDllDir", "");
                java.util.Collections.addAll(cmd, "-machine", "virt", "-cpu", "max",
                        "-m", "512", "-smp", "2", "-no-reboot", "-display", "none",
                        "-device", "virtio-net-pci,netdev=net0",
                        "-netdev", "user,id=net0");
                // ★ qemu 的 romfile（efi-virtio.rom）在 QemuGuest\share 里，而
                //   qemu-system-aarch64.exe 在 armlayer\runtime\ —— 不显式给数据目录
                //   它就找不到 rom，sysfs 里连 eth0 都不会出现（guest 侧表现为
                //   ifconfig: SIOCSIFADDR: No such device）。
                if (!dllDir.isEmpty()) {
                    java.io.File share = new java.io.File(dllDir, "share");
                    if (share.isDirectory()) {
                        cmd.add("-L");
                        cmd.add(share.getAbsolutePath());
                    }
                }
                String conLog = System.getProperty("armlayer.console", "");
                cmd.add("-chardev");
                cmd.add("file,id=cons,path=" + (conLog.isEmpty() ? "arm_console.log" : conLog));
                cmd.add("-serial");
                cmd.add("chardev:cons");
                cmd.add("-chardev");
                cmd.add("socket,id=rpc,host=127.0.0.1,port=" + port + ",server=on,wait=off");
                cmd.add("-serial");
                cmd.add("chardev:rpc");
                cmd.add("-kernel");
                cmd.add(kernelPath);
                cmd.add("-initrd");
                cmd.add(initrdPath);
                cmd.add("-append");
                cmd.add("console=ttyAMA0 rdinit=/init panic=-1");

                ProcessBuilder pb = new ProcessBuilder(cmd);
                pb.redirectErrorStream(true);
                // qemu 起不来时原因全在它的输出里（找不到 rom、参数拼错、DLL 缺失…），
                // 原来直接 DISCARD 掉，等于把唯一的线索扔了。这里落到文件里。
                String qemuErr = System.getProperty("armlayer.qemuErr", "");
                if (!qemuErr.isEmpty()) {
                    pb.redirectOutput(ProcessBuilder.Redirect.appendTo(new java.io.File(qemuErr)));
                } else {
                    pb.redirectOutput(ProcessBuilder.Redirect.DISCARD);
                }
                // ★ qemu-system-aarch64.exe 的依赖 DLL 不在它自己目录里（随包放在 QemuGuest\），
                //   缺 DLL 的退出码是 **-1073741515 (0xC0000135 STATUS_DLL_NOT_FOUND)**，
                //   而 QEMU 在 stderr 上一个字都不打 —— 不把目录塞进 PATH 就只能看到"退出 rc=-1073741515"。
                if (!dllDir.isEmpty()) {
                    String oldPath = pb.environment().get("PATH");
                    pb.environment().put("PATH", dllDir + java.io.File.pathSeparator
                            + (oldPath == null ? "" : oldPath));
                }
                System.err.println("[armlayer] 启动 " + String.join(" ", cmd));
                qemuProc = pb.start();
            }

            long deadline = System.currentTimeMillis() + 60_000;
            while (System.currentTimeMillis() < deadline) {
                try {
                    rpcSock = new java.net.Socket("127.0.0.1", port);
                    rpcSock.setTcpNoDelay(true);
                    break;
                } catch (java.io.IOException e) {
                    if (qemuProc != null && !qemuProc.isAlive())
                        throw new IllegalStateException("qemu 已退出 rc=" + qemuProc.exitValue());
                    Thread.sleep(150);
                }
            }
            if (rpcSock == null) throw new IllegalStateException("连不上串口端口 " + port);
            System.err.println("[armlayer] 串口已连上 :" + port);

            in = new java.io.BufferedReader(
                    new java.io.InputStreamReader(rpcSock.getInputStream(), "UTF-8"));
            out = new java.io.OutputStreamWriter(rpcSock.getOutputStream(), "UTF-8");

            long end = System.currentTimeMillis() + 120_000;
            String ready = null;
            while (System.currentTimeMillis() < end) {
                ready = in.readLine();
                if (ready == null) break;
                ready = ready.replace("\r", "").trim();
                if (ready.isEmpty()) continue;
                if (ready.startsWith("CB ")) {
                    System.err.println("[armlayer] 处理回调: " + ready);
                    ArmLayer.handleCb(ready, out);
                    continue;
                }
                if (ready.startsWith("READY")) break;
                System.err.println("[armlayer] 启动期其它行: " + ready);
            }
            System.err.println("[armlayer] READY 行 = " + ready);
            if (ready == null || !ready.startsWith("READY"))
                throw new IllegalStateException("armlayer 没就绪: " + ready);
            started = true;
        } catch (Throwable e) {
            System.err.println("[armlayer] system 传输启动异常: " + e);
            shutdown();
            throw new IllegalStateException("armlayer 启动失败: " + e, e);
        }
    }

    /** 挑一个空闲端口给串口 socket 用（固定口会被上一次残留的 QEMU 占死）。 */
    private static int pickFreePort() {
        for (int port = 27411; port <= 27460; port++) {
            try (java.net.ServerSocket s = new java.net.ServerSocket(port, 1,
                    java.net.InetAddress.getByName("127.0.0.1"))) {
                return port;
            } catch (java.io.IOException ignored) {
                // 被占用，试下一个
            }
        }
        return 27411;
    }

    /** 停掉 qemu 与 socket（宿主退出/切换时调，避免留下孤儿进程）。
     *  ⚠ 不能叫 stop()：壳自己声明了一个 native stop()（见本文件靠后），重名即编译不过。 */
    public static synchronized void shutdown() {
        started = false;
        try { if (out != null) out.flush(); } catch (Throwable ignored) { }
        try { if (rpcSock != null) rpcSock.close(); } catch (Throwable ignored) { }
        rpcSock = null;
        try { if (qemuProc != null) qemuProc.destroyForcibly(); } catch (Throwable ignored) { }
        qemuProc = null;
        in = null;
        out = null;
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