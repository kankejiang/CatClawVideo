package android.database.sqlite;

/**
 * <code>android.database.sqlite.SQLiteOpenHelper</code> 的桩。
 *
 * <p>壳的缓存层用它建库（onCreate/onUpgrade）。我们把 onCreate/onUpgrade 正常回调，
 * 让壳自己的建表语句走到 {@link SQLiteDatabase#execSQL} 被忽略即可。</p>
 */
public abstract class SQLiteOpenHelper {

    private final android.content.Context context;
    private final String name;
    private final int version;
    private SQLiteDatabase db;

    public SQLiteOpenHelper(android.content.Context context, String name, SQLiteDatabase.CursorFactory factory, int version) {
        this.context = context;
        this.name = name;
        this.version = version;
    }

    public SQLiteOpenHelper(android.content.Context context, String name, SQLiteDatabase.CursorFactory factory, int version, Object errorHandler) {
        this(context, name, factory, version);
    }

    public String getDatabaseName() { return name; }

    public synchronized SQLiteDatabase getWritableDatabase() {
        if (db == null) {
            db = SQLiteDatabase.openOrCreateDatabase(name, null, null);
            onCreate(db);
        }
        return db;
    }

    public synchronized SQLiteDatabase getReadableDatabase() { return getWritableDatabase(); }

    public synchronized void close() {
        if (db != null) { db.close(); db = null; }
    }

    public void onConfigure(SQLiteDatabase db) { }

    public abstract void onCreate(SQLiteDatabase db);

    public abstract void onUpgrade(SQLiteDatabase db, int oldVersion, int newVersion);

    public void onDowngrade(SQLiteDatabase db, int oldVersion, int newVersion) { }

    public void onOpen(SQLiteDatabase db) { }

    public void setWriteAheadLoggingEnabled(boolean enabled) { }
}
