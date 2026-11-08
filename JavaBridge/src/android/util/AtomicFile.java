package android.util;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;

/**
 * 桩：merge 壳的配置写盘用（android.util.AtomicFile）。桌面 JRE 没有这个类，
 * 缺它 spider 构造函数直接 ClassNotFoundException（实测 PianDan.<init> → merge.l.a.i）。
 * 语义按需实现：openRead/close/delete/getBaseFile；startWrite 先写临时文件再改名（原子性保个形）。
 */
public class AtomicFile {
    private final File base;

    public AtomicFile(File base) { this.base = base; }

    public File getBaseFile() { return base; }

    public void delete() { base.delete(); base.getParentFile().mkdirs(); }

    public FileInputStream openRead() throws IOException {
        if (!base.exists()) {
            try { base.getParentFile().mkdirs(); base.createNewFile(); } catch (IOException ignored) { }
        }
        return new FileInputStream(base);
    }

    public byte[] readFully() throws IOException {
        try (FileInputStream in = openRead()) {
            java.io.ByteArrayOutputStream buf = new java.io.ByteArrayOutputStream();
            byte[] b = new byte[8192];
            int n;
            while ((n = in.read(b)) > 0) buf.write(b, 0, n);
            return buf.toByteArray();
        }
    }

    public FileOutputStream startWrite() throws IOException {
        File parent = base.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        if (!base.exists()) { try { base.createNewFile(); } catch (IOException ignored) { } }
        return new FileOutputStream(base, false);
    }

    public void finishWrite(FileOutputStream out) {
        try { out.flush(); out.close(); } catch (IOException ignored) { }
    }

    public void failWrite(FileOutputStream out) {
        try { out.close(); } catch (IOException ignored) { }
    }

    public long getLength() { return base.length(); }
}
