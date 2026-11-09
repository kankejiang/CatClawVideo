package android.database.sqlite;

/** 桩：SQLite 异常。 */
public class SQLiteException extends RuntimeException {
    public SQLiteException() { super(); }
    public SQLiteException(String msg) { super(msg); }
    public SQLiteException(String msg, Throwable cause) { super(msg, cause); }
}
