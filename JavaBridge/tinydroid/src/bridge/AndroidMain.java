package bridge;

import android.content.Context;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.PrintStream;
import java.net.ServerSocket;
import java.net.Socket;

/**
 * Tinydroid / 真 Android 上的桥入口（第三种运行方案）。
 *
 * <p>与 QEMU guest 的 {@link GuestMain} 区别：这里跑在完整 AOSP 框架里，
 * 主线程已有 Looper，也不需要伪造 ActivityThread；使用真实 Application Context，
 * 由 {@link Art#setAndroidContext} 接入后走真实框架 + 挂载订阅 jar assets。</p>
 */
public final class AndroidMain {

    private AndroidMain() { }

    public static void start(Context context, int port) {
        final Context app = context.getApplicationContext();
        Thread t = new Thread(() -> loop(app, port), "catclaw-bridge");
        t.setDaemon(false);
        t.start();
    }

    private static void loop(Context context, int port) {
        try {
            File data = context.getFilesDir() != null ? context.getFilesDir().getParentFile() : null;
            if (data == null) data = context.getFilesDir();
            if (data == null) data = new File(context.getDataDir(), "files");
            data.mkdirs();
            System.setProperty("data.dir", data.getAbsolutePath());
            System.setProperty("bridge.keepStdio", "1");
            System.setProperty("java.net.preferIPv4Stack", "true");
            Art.setAndroidContext(context);
            System.err.println("[android] bridge 监听 :" + port
                    + " vm=" + System.getProperty("java.vm.name")
                    + " ver=" + System.getProperty("java.vm.version")
                    + " sdk=" + android.os.Build.VERSION.SDK_INT
                    + " abi=" + android.os.Build.CPU_ABI
                    + " abis=" + java.util.Arrays.toString(android.os.Build.SUPPORTED_ABIS)
                    + " data.dir=" + data.getAbsolutePath());
            try (ServerSocket ss = new ServerSocket(port)) {
                while (true) {
                    Socket s = ss.accept();
                    System.setIn(new BufferedInputStream(s.getInputStream()));
                    PrintStream out = new PrintStream(
                            new BufferedOutputStream(s.getOutputStream()), false, "UTF-8");
                    System.setOut(out);
                    try {
                        Server.main(new String[0]);
                    } catch (Throwable e) {
                        e.printStackTrace();
                    } finally {
                        out.flush();
                        try { s.close(); } catch (IOException ignored) { }
                    }
                }
            }
        } catch (Throwable e) {
            e.printStackTrace();
        }
    }
}
