package android.content.res;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * AssetManager 桩（2026-11-08，B+C 方案打通 FishGuard 装载链的关键）。
 *
 * <p>背景：壳的 FishSoLoader 先读 {@code assets/FishGuard.md5} 拿到各 ABI 的 so 校验值，
 * 再从同一 assets 里取出 {@code FishGuard-v8.so} / {@code -v7.so}。桌面 JRE 上原来的
 * Context 桩**没有 getAssets()**，调用直接 NoSuchMethodError 被壳吞掉，于是日志里只有
 * 一句 {@code [FishSoLoader] missing md5 meta: arm64-v8a} + {@code prepare returned empty}，
 * 壳判定装载失败 → 所有爬虫退化成 hostAdmission 占位。</p>
 *
 * <p>这里把「当前正在装载的 jar」当成 asset 源：桥在 load 之前调
 * {@link #setSourceJar(String)}，之后 {@code open("FishGuard.md5")} 就直接从该 jar 的
 * {@code assets/} 条目里读，语义与真机一致（真机上 asset 来自 APK，这里是订阅 jar）。</p>
 */
public class AssetManager {

    private static volatile String sourceJar;

    /** 桥在装载 jar 之前设置：这个 jar 的 assets/ 就是壳能看到的资源。 */
    public static void setSourceJar(String path) { sourceJar = path; }
    public static String getSourceJar() { return sourceJar; }

    private static ZipFile openZip() throws IOException {
        String p = sourceJar;
        if (p == null || !new File(p).isFile()) throw new IOException("asset 源缺失: " + p);
        return new ZipFile(p);
    }

    /** 与 Android 一致：名字不带 "assets/" 前缀，内部自动补。 */
    private static String entryName(String name) {
        if (name.startsWith("assets/")) return name;
        return "assets/" + name;
    }

    public InputStream open(String fileName) throws IOException {
        System.err.println("[assets] open(" + fileName + ") 源=" + sourceJar);
        ZipFile z = openZip();
        try {
            ZipEntry e = z.getEntry(entryName(fileName));
            if (e == null) {
                System.err.println("[assets] 缺条目 " + entryName(fileName) + "（源 " + sourceJar + "）");
                throw new IOException("File not found: " + fileName);
            }
            byte[] data = readAll(z.getInputStream(e));
            return new ByteArrayInputStream(data);
        } finally {
            z.close();
        }
    }

    public InputStream open(String fileName, int accessMode) throws IOException { return open(fileName); }

    /** 列出 assets/ 下的条目（Android 语义：目录名不带 assets/ 前缀）。 */
    public String[] list(String path) throws IOException {
        System.err.println("[assets] list(" + path + ") 源=" + sourceJar);
        ZipFile z = openZip();
        try {
            String prefix = "assets/" + (path == null || path.isEmpty() ? "" : path.endsWith("/") ? path : path + "/");
            List<String> out = new ArrayList<>();
            var en = z.entries();
            while (en.hasMoreElements()) {
                String n = en.nextElement().getName();
                if (!n.startsWith(prefix)) continue;
                String rest = n.substring(prefix.length());
                int slash = rest.indexOf('/');
                out.add(slash < 0 ? rest : rest.substring(0, slash + 1));
            }
            return out.toArray(new String[0]);
        } finally {
            z.close();
        }
    }

    private static byte[] readAll(InputStream in) throws IOException {
        try (InputStream i = in) {
            java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = i.read(buf)) > 0) b.write(buf, 0, n);
            return b.toByteArray();
        }
    }
}
