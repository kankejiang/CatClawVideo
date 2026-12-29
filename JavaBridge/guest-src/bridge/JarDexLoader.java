package bridge;

import dalvik.system.DexClassLoader;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Tinydroid / 真 Android 下的 DexClassLoader：额外支持从订阅 jar 里读取 resources。
 *
 * <p>ftyguard 壳的 {@code DexNative.<clinit>} 用
 * {@code Init.classLoader().getResourceAsStream("assets/ftyguard_v8.so")} 取 ARM64 so；
 * Tinydroid 的 DexClassLoader 不把 jar 条目暴露成资源流，导致 so 提不出来、native 没注册、
 * {@code DexNative.getLoader()} 返回 null，最终壳的 Init 注入失败。这里补上从 jar 读资源。</p>
 */
public final class JarDexLoader extends DexClassLoader {

    private final String jarPath;

    public JarDexLoader(String dexPath, String optimizedDirectory, String librarySearchPath,
                        ClassLoader parent, String jarPath) {
        super(dexPath, optimizedDirectory, librarySearchPath, parent);
        this.jarPath = jarPath;
    }

    @Override
    public InputStream getResourceAsStream(String name) {
        try {
            InputStream in = openJar(name);
            if (in != null) return in;
        } catch (Throwable ignored) {
        }
        return super.getResourceAsStream(name);
    }

    private InputStream openJar(String name) throws IOException {
        if (jarPath == null || jarPath.isEmpty()) return null;
        File f = new File(jarPath);
        if (!f.isFile()) return null;
        ZipFile z = new ZipFile(f);
        try {
            ZipEntry e = z.getEntry(name);
            if (e == null && !name.startsWith("assets/")) e = z.getEntry("assets/" + name);
            if (e == null && name.startsWith("assets/")) e = z.getEntry(name.substring("assets/".length()));
            if (e == null) return null;
            ByteArrayOutputStream bo = new ByteArrayOutputStream();
            byte[] buf = new byte[65536];
            try (InputStream in = z.getInputStream(e)) {
                int n;
                while ((n = in.read(buf)) > 0) bo.write(buf, 0, n);
            }
            return new ByteArrayInputStream(bo.toByteArray());
        } finally {
            z.close();
        }
    }
}
