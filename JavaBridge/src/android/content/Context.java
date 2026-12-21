package android.content;

import android.content.pm.ApplicationInfo;
import java.io.File;
import java.util.Map;

/** 桌面环境的 Context 实现（stub）：spider jar 在 PC 上运行所需的 android.content.Context。 */
public class Context {

    public static final int MODE_PRIVATE = 0;
    public static final int MODE_WORLD_READABLE = 1;
    public static final int MODE_WORLD_WRITEABLE = 2;
    public static final int MODE_APPEND = 3;

    /** 系统服务名（TVBox 系爬虫用 {@code getSystemService(Context.WIFI_SERVICE)} 取本机 IP）。 */
    public static final String WIFI_SERVICE = "wifi";
    public static final String CONNECTIVITY_SERVICE = "connectivity";
    public static final String ACTIVITY_SERVICE = "activity";
    public static final String NOTIFICATION_SERVICE = "notification";

    private final File baseDir = new File(System.getProperty("user.dir"), "data");

    public File getFilesDir() { File f = new File(baseDir, "files"); f.mkdirs(); System.err.println("[ctx] getFilesDir → " + f.getAbsolutePath()); return f; }
    public File getCacheDir() { File f = new File(baseDir, "cache"); f.mkdirs(); return f; }
    public File getExternalFilesDir(String type) { File f = new File(baseDir, "external" + (type == null ? "" : "/" + type)); f.mkdirs(); return f; }
    public File getDir(String name, int mode) { File f = new File(baseDir, name); f.mkdirs(); return f; }
    public File getNoBackupFilesDir() { return getFilesDir(); }
    public File getExternalCacheDir() { return getExternalFilesDir("cache"); }

    // ═══════════════════════════════════════════════════════════════════
    //  Guard 壳框架链路（2026-09-24 实测，缺一个就 NoSuchMethodError 断链）：
    //    · InitOrigin.init(ctx)          → Context.getDatabasePath(String)
    //    · Pan.showInputQRCode()         → Context.getResources()  ← 扫码登录第一步
    //  两者原来都没实现，被 InitOrigin/壳的 try/catch 吞掉，表现为「点登入自己网盘没反应」。
    // ═══════════════════════════════════════════════════════════════════

    /** 数据库目录（真实 Android 为 /data/data/<pkg>/databases/<name>）。 */
    public File getDatabasePath(String name) {
        File f = new File(getDir("databases", 0), name);
        File p = f.getParentFile();
        if (p != null) p.mkdirs();
        // 留痕（2026-10-01 网盘登录态排障）：壳若把登录态放数据库，必先经过这里。
        System.err.println("[db] getDatabasePath(" + name + ") → " + f.getAbsolutePath()
                + (f.isFile() ? " 已存在 " + f.length() + "B" : " 不存在"));
        return f;
    }

    public File getDataDir() { return baseDir; }
    public File getCodeCacheDir() { return getCacheDir(); }
    public File getObbDir() { return getExternalFilesDir("obb"); }
    public File[] getExternalFilesDirs(String type) { return new File[]{ getExternalFilesDir(type) }; }
    public File[] getExternalCacheDirs() { return new File[]{ getExternalCacheDir() }; }
    public File[] getExternalMediaDirs() { return new File[]{ getExternalFilesDir("media") }; }

    public java.io.FileOutputStream openFileOutput(String name, int mode) throws java.io.FileNotFoundException {
        File f = new File(getFilesDir(), name);
        System.err.println("[file] openFileOutput(" + name + ") → " + f.getAbsolutePath());
        return new java.io.FileOutputStream(f);
    }

    public java.io.FileInputStream openFileInput(String name) throws java.io.FileNotFoundException {
        File f = new File(getFilesDir(), name);
        System.err.println("[file] openFileInput(" + name + ") → " + (f.isFile() ? "存在 " + f.length() + "B" : "不存在"));
        return new java.io.FileInputStream(f);
    }

    public String[] fileList() {
        String[] r = getFilesDir().list();
        r = r == null ? new String[0] : r;
        System.err.println("[file] fileList() → " + r.length + " 项" + (r.length > 0 ? "：" + String.join(",", r) : ""));
        return r;
    }

    /**
     * Asset 表（2026-11-08 新增）：壳的 FishSoLoader 靠它读 assets/FishGuard.md5 + .so。
     * 源 jar 由桥在装载前通过 {@link android.content.res.AssetManager#setSourceJar} 指定。
     */
    public android.content.res.AssetManager getAssets() { return new android.content.res.AssetManager(); }

    /** 资源表桩：字符串空串、尺寸 0、drawable null（详见 {@link android.content.res.Resources}）。 */
    public android.content.res.Resources getResources() { return new android.content.res.Resources(); }
    public android.content.res.Resources.Theme getTheme() { return new android.content.res.Resources.Theme(); }

    public String getPackageResourcePath() { return ""; }
    public String getPackageCodePath() { return ""; }
    public int checkCallingOrSelfPermission(String permission) { return 0; }

    // 2026-12-21：壳的后台轮询线程（merge.n.run / 夸父盘状态机）每 50ms 调一次 getPackageName，
    // 每次都打一行 System.err → QEMU 串口被刷爆（实测 7 条轮询线程 ~300 行/秒；宿主流式日志一慢
    // 就反压串口，guest 全体线程卡死在 System.err 锁上 = 「桥卡死、detailContent 超时、00:00 黑屏」）。
    // 正常路径不再逐次打印；要排障时设 -Dcatclaw.stubLog=1 或环境变量 CATCLAW_STUB_LOG=1。
    private static final boolean STUB_LOG = "1".equals(System.getProperty("catclaw.stubLog"))
            || "1".equals(System.getenv("CATCLAW_STUB_LOG"));
    private static final java.util.concurrent.atomic.AtomicLong PKG_LOGGED =
            new java.util.concurrent.atomic.AtomicLong(-1_000_000L);

    public String getPackageName() {
        if (STUB_LOG) {
            System.err.println("[ctx] getPackageName");
        } else {
            long now = System.currentTimeMillis();
            long last = PKG_LOGGED.get();
            if (now - last > 60_000L && PKG_LOGGED.compareAndSet(last, now)) {
                System.err.println("[ctx] getPackageName（高频调用已静默，仅每 60s 提示一次）");
            }
        }
        return "com.catclaw.video";
    }
    /**
     * ApplicationInfo（2026-11-08）：壳的 FishSoLoader 用 {@code sourceDir} 当"APK 路径"，
     * 直接 zip 打开它读 {@code assets/FishGuard.md5} + {@code .so}（不是走 getAssets()！
     * 实测：加了 getAssets() 桩后壳一次都没调用它）。所以这里把 sourceDir 指向
     * 当前装载的 jar（桥通过 {@link android.content.res.AssetManager#setSourceJar} 设置）。
     */
    public ApplicationInfo getApplicationInfo() {
        System.err.println("[ctx] getApplicationInfo");
        ApplicationInfo ai = new ApplicationInfo();
        String jar = android.content.res.AssetManager.getSourceJar();
        if (jar != null) {
            ai.sourceDir = jar;
            ai.publicSourceDir = jar;
        }
        ai.dataDir = getDataDir().getAbsolutePath();
        ai.nativeLibraryDir = new java.io.File(getDataDir(), "lib").getAbsolutePath();
        ai.primaryCpuAbi = "arm64-v8a";
        return ai;
    }

    // 2026-10-02 网盘登录态排障：壳在扫码确认后从不写 spUtils（已知问题，见 docs/调试报告-夸克登录态-20261001.md）。
    // 给本入口加调用栈留痕 —— 若保存链路到达桩，这里能直接看到壳的调用方；全程无输出则说明断在更上游。
    public SharedPreferences getSharedPreferences(String name, int mode) {
        try {
            StringBuilder sb = new StringBuilder("[prefs] getSharedPreferences(").append(name).append(") ← ");
            for (StackTraceElement f : new Throwable().getStackTrace()) {
                if (f.getClassName().startsWith("android.") || f.getClassName().startsWith("java.")) continue;
                sb.append(f.getClassName()).append('.').append(f.getMethodName()).append(':').append(f.getLineNumber()).append(' ');
                if (sb.length() > 400) break;
            }
            System.err.println(sb);
        } catch (Throwable ignored) { }
        return new MemPrefs(name);
    }
    public SharedPreferences getSharedPreferences(File file, int mode) { return new MemPrefs(file == null ? null : file.getName()); }
    public boolean deleteSharedPreferences(String name) { PrefsStore.drop(name); return true; }

    public String getString(int resId) { return ""; }
    public String getString(int resId, Object... formatArgs) { return ""; }

    /** ContentResolver：爬虫读系统设置/媒体库时用（实测 2026-09-16「瓜子」站因缺此方法整站挂）。 */
    public android.content.ContentResolver getContentResolver() {
        return new android.content.ContentResolver();
    }

    /**
     * PackageManager：TVBox 系爬虫用它读自身包名/签名做校验（<c>merge.cn.F5</c> 在端口调整线程里调）。
     * 缺这个 getter 会抛 <c>NoSuchMethodError: android.content.pm.PackageManager
     * android.content.Context.getPackageManager()</c> → 整条后台线程死掉。
     */
    public android.content.pm.PackageManager getPackageManager() {
        return new android.content.pm.PackageManager();
    }

    /** 主线程 Looper（部分爬虫用它 post 回调）。 */
    public android.os.Looper getMainLooper() {
        return android.os.Looper.getMainLooper();
    }

    /**
     * 系统服务：只实现爬虫真正会用的那几个（原来一律返回 null →
     * {@code WifiManager.getConnectionInfo().getIpAddress()} 直接 NPE，
     * 导致 TVBox 系 ProxyOrigin 取不到本机 IP，本地代理地址拼不出来）。
     */
    public Object getSystemService(String name) {
        if (name == null) return null;
        switch (name) {
            case WIFI_SERVICE:
                return new android.net.wifi.WifiManager();
            case "window":
                return new android.view.WindowManager();
            default:
                return null;
        }
    }
    public String getSystemServiceName(Class<?> serviceClass) { return null; }

    public java.lang.ClassLoader getClassLoader() { return Context.class.getClassLoader(); }
    public boolean isRestricted() { return false; }
    public int checkSelfPermission(String permission) { return 0; }
    public Context getApplicationContext() { return this; }

    /**
     * SharedPreferences 桩：按 <b>prefs 文件名</b>定位存储（真机是 {@code shared_prefs/<name>.xml}
     * 一个文件一套键），并写回磁盘。所有 name 共用一张全局 Map 会让 {@code spUtils}（cookie）
     * 与 {@code myDrive_useState}（启用开关）互相串数据，且重启全丢。
     */
    public static class MemPrefs implements SharedPreferences {
        private final String name;

        public MemPrefs() { this(null); }
        public MemPrefs(String prefsName) { name = PrefsStore.normalize(prefsName); }

        /** 可读的 prefs 文件名（诊断与宿主读登录态用）。 */
        public String prefsName() { return name; }

        private Map<String, Object> store() { return PrefsStore.store(name); }

        @Override public String getString(String key, String defValue) {
            Object v = store().get(key);
            // 留痕：凭据类键的"读"必须看得见 —— 只看到写会误判"没写"，
            // 实际可能是 jar 根本没走 SharedPreferences 这条路（2026-09-25 网盘登录态排障）
            boolean cred = key != null && (key.contains("_ck") || key.endsWith("St") || key.contains("token") || key.contains("_ut"));
            // 2026-11-08：FishGuard 壳的"本地配置"就存在 prefs 里（键名 fish_req/fish_resp/content/tag…），
            // 排障时必须看到**全部**读键，只打凭据类会漏掉配置本身。
            System.err.println("[prefs 全量读] " + name + "." + key + " → "
                    + (v instanceof String s2 ? (s2.isEmpty() ? "空" : s2.length() + "B") : v == null ? "缺省" : String.valueOf(v)));
            if (cred) { }
            return v instanceof String ? (String) v : defValue;
        }
        @Override public java.util.Set<String> getStringSet(String key, java.util.Set<String> defValue) { Object v = store().get(key); return v instanceof java.util.Set ? (java.util.Set<String>) v : defValue; }
        @Override public int getInt(String key, int defValue) { Object v = store().get(key); return v instanceof Integer ? (Integer) v : defValue; }
        @Override public long getLong(String key, long defValue) { Object v = store().get(key); return v instanceof Long ? (Long) v : defValue; }
        @Override public float getFloat(String key, float defValue) { Object v = store().get(key); return v instanceof Float ? (Float) v : defValue; }
        @Override public boolean getBoolean(String key, boolean defValue) { Object v = store().get(key); return v instanceof Boolean ? (Boolean) v : defValue; }
        @Override public boolean contains(String key) { return store().containsKey(key); }
        @Override public java.util.Map<String, ?> getAll() { return new java.util.LinkedHashMap<>(store()); }
        @Override public SharedPreferences.Editor edit() {
            System.err.println("[prefs] edit(" + name + ")");
            return new MemEditor(name);
        }
        @Override public void registerOnSharedPreferenceChangeListener(OnSharedPreferenceChangeListener l) { }
        @Override public void unregisterOnSharedPreferenceChangeListener(OnSharedPreferenceChangeListener l) { }
    }
    /**
     * Editor 桩：与旧实现一致地<b>立即写入</b>（不等 commit/apply）—— 第三方 jar 里
     * {@code edit().putString(..)} 漏调 apply 的写法不少见，攒到 commit 会静默丢；
     * commit/apply 只负责把该 prefs 落盘。
     */
    public static class MemEditor implements SharedPreferences.Editor {
        private final String name;
        MemEditor(String prefsName) { name = PrefsStore.normalize(prefsName); }
        private Map<String, Object> store() { return PrefsStore.store(name); }

        /**
         * 一律走 {@link PrefsStore#put}：那里会登记「本进程动过这个键」，
         * 落盘时只盖自己动过的键 —— 多个桥 JVM 并存时才不会互相覆盖（见 PrefsStore）。
         */
        @Override public SharedPreferences.Editor putString(String k, String v) {
            PrefsStore.put(name, k, v);
            if (v != null && !v.isEmpty()) System.err.println("[prefs] put " + name + "." + k + " len=" + v.length());
            return this;
        }
        @Override public SharedPreferences.Editor putStringSet(String k, java.util.Set<String> v) { PrefsStore.put(name, k, v); return this; }
        @Override public SharedPreferences.Editor putInt(String k, int v) { PrefsStore.put(name, k, v); return this; }
        @Override public SharedPreferences.Editor putLong(String k, long v) { PrefsStore.put(name, k, v); return this; }
        @Override public SharedPreferences.Editor putFloat(String k, float v) { PrefsStore.put(name, k, v); return this; }
        @Override public SharedPreferences.Editor putBoolean(String k, boolean v) { PrefsStore.put(name, k, v); return this; }
        @Override public SharedPreferences.Editor remove(String k) { PrefsStore.remove(name, k); return this; }
        @Override public SharedPreferences.Editor clear() { PrefsStore.clearAll(name); return this; }
        @Override public boolean commit() { return PrefsStore.flush(name); }
        @Override public void apply() { PrefsStore.flush(name); }
    }

    // ── 自动补齐：jar 引用到但桩缺失的成员（android-33 签名，空实现）──
    public void startActivity(android.content.Intent p0) { }
    public java.lang.Object getSystemService(java.lang.Class p0) { return null; }
}
