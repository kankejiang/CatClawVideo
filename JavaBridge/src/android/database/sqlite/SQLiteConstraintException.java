package android.database.sqlite;

/** 桩：唯一约束冲突异常。 */
public class SQLiteConstraintException extends SQLiteException {
    public SQLiteConstraintException() { super(); }
    public SQLiteConstraintException(String msg) { super(msg); }
}
