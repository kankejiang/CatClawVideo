package android.database.sqlite;

public class SQLiteDatabase {
    public interface CursorFactory { }
    public static SQLiteDatabase openOrCreateDatabase(String path, android.database.sqlite.SQLiteDatabase.CursorFactory factory, Object hook) { return new SQLiteDatabase(); }
    public void execSQL(String sql) { }
    public void close() { }
    public void delete(String table, String where, String[] args) { }
    public long insert(String table, String nullHack, android.content.ContentValues values) { return -1; }
    public android.database.Cursor query(String table, String[] cols, String sel, String[] args, String group, String having, String order) { return null; }
}
