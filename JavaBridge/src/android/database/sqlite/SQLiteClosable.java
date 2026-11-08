package android.database.sqlite;

/**
 * <code>android.database.sqlite.SQLiteClosable</code> 的桩。
 *
 * <p>壳（FishGuard）在 {@code merge.A.U0.<clinit>} 里就要用 SQLite 存历史/配置，
 * 它继承链上出现 {@code SQLiteClosable}，缺了这一步直接
 * <code>ClassNotFoundException: android.database.sqlite.SQLiteClosable</code>，
 * 整个 homeContent 就崩在门口。</p>
 *
 * <p>语义：真实实现是引用计数（acquire/release + onAllReferencesReleased）。
 * 我们不需要真的回收，把计数维护住即可。</p>
 */
public abstract class SQLiteClosable implements java.io.Closeable {

    private int references = 1;

    protected abstract void onAllReferencesReleased();

    public void acquireReference() {
        synchronized (this) { references++; }
    }

    public void releaseReference() {
        boolean release;
        synchronized (this) { release = --references == 0; }
        if (release) onAllReferencesReleased();
    }

    public void releaseReferenceFromContainer() {
        releaseReference();
    }

    @Override
    public void close() {
        releaseReference();
    }
}
