package bridge;

import android.app.Application;
import android.content.Context;
import android.content.res.AssetManager;

/**
 * Tinydroid / 真 Android 下的爬虫 Application：
 * <ul>
 *   <li>必须是 {@link Application} 子类 —— 壳的 Init 类有一个 {@code android.app.Application}
 *       字段，桥要把它反射灌进去；若只是 ContextWrapper 会抛 IllegalArgumentException；</li>
 *   <li>其余调用通过 {@code attachBaseContext(真实 Application)} 委托给真框架；</li>
 *   <li>只把 {@link #getAssets()} 换成挂载了订阅 jar assets 的 AssetManager
 *       （壳的 ftyguard/FishGuard 会从 assets 里读 .so 和 md5 清单）。</li>
 * </ul>
 *
 * <p>由 {@code bridge.Art.spiderCtx(jarPath)} 反射创建；只在真 Android 路径使用，
 * QEMU guest 仍走 ui_stub.dex 的桩 Context。</p>
 */
public final class AndroidCtx extends Application {

    private final AssetManager assets;

    public AndroidCtx(Context base, AssetManager assets) {
        super();
        attachBaseContext(base);
        this.assets = assets;
    }

    @Override
    public AssetManager getAssets() {
        return assets != null ? assets : super.getAssets();
    }

    @Override
    public Context getApplicationContext() {
        return this;
    }

    /** 壳的 native 会开 SQLite（databases/tv）；真 ContextImpl 不保证建目录，这里补上。 */
    @Override
    public java.io.File getDatabasePath(String name) {
        java.io.File db = new java.io.File(getFilesDir().getParentFile(), "databases");
        db.mkdirs();
        return new java.io.File(db, name);
    }
}
