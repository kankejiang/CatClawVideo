package android.database.sqlite;

/**
 * <code>android.database.sqlite.SQLiteDatabase</code> 的桩。
 *
 * <p>2026-11-08 实测：壳在真正跑站点逻辑时会建库、插历史、查缓存。
 * 完整 SQL 引擎没必要 —— 这些表壳只用来做"有就查、没有就写"的缓存，
 * 我们让查询返回空游标、写入返回自增 id 即可让流程继续。</p>
 */
public class SQLiteDatabase extends SQLiteClosable {

    public interface CursorFactory { }

    private static int autoId = 1;

    public static SQLiteDatabase openOrCreateDatabase(String path, CursorFactory factory, Object hook) {
        return new SQLiteDatabase();
    }

    public static SQLiteDatabase openDatabase(String path, CursorFactory factory, int flags) {
        return new SQLiteDatabase();
    }

    @Override protected void onAllReferencesReleased() { }

    public void execSQL(String sql) { }

    public void execSQL(String sql, Object[] bindArgs) { }

    public void close() { }

    public void delete(String table, String where, String[] args) { }

    public long insert(String table, String nullHack, android.content.ContentValues values) { return autoId++; }

    public long insertOrThrow(String table, String nullHack, android.content.ContentValues values) { return insert(table, nullHack, values); }

    public long replace(String table, String nullHack, android.content.ContentValues values) { return insert(table, nullHack, values); }

    public long replaceOrThrow(String table, String nullHack, android.content.ContentValues values) { return insert(table, nullHack, values); }

    public int update(String table, android.content.ContentValues values, String where, String[] args) { return 0; }

    /** 空结果集：壳读不到数据会自己走"没有缓存"的分支，正是我们要的。 */
    public android.database.Cursor query(String table, String[] cols, String sel, String[] args,
                                         String group, String having, String order) {
        return new android.database.EmptyCursor();
    }

    public android.database.Cursor query(String table, String[] cols, String sel, String[] args,
                                         String group, String having, String order, String limit) {
        return new android.database.EmptyCursor();
    }

    public android.database.Cursor rawQuery(String sql, String[] args) {
        return new android.database.EmptyCursor();
    }

    public void beginTransaction() { }

    public void endTransaction() { }

    public void setTransactionSuccessful() { }

    public boolean isOpen() { return true; }

    public boolean isReadOnly() { return false; }

    public void setVersion(int v) { }

    public int getVersion() { return 1; }
}
