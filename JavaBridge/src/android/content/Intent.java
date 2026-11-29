package android.content;

import android.net.Uri;

import java.util.HashMap;
import java.util.Map;

/**
 * android.content.Intent 桩（宿主/guest 的 jar 期 Android 环境用）。
 *
 * <p><b>2026-11-30 修复</b>：网盘登录扫码链路在点击「我的夸父」后会构造
 * <code>new Intent().setData(Uri.parse(...))</code>，但本桩原先没有
 * <code>setData(Uri)</code>，guest 抛 <code>NoSuchMethodError</code>（日志里
 * <code>setData(Landroid/net/Uri;)Landroid/content/Intent;</code>，声明在
 * /ui_stub.dex）⇒ 登录线程静默死掉，宿主永远收不到二维码 ui-dialog。
 * 本次除补 setData 外，把所有链式方法从 `return null` 改成 `return this`
 * （jar 普遍写成组合调用，null 会变成 NPE），并让 putExtra/getXxxExtra、
 * setData/getData、setAction/getAction 真正存取值。</p>
 */
public class Intent {
    private ComponentName component;
    private Uri data;
    private String action;
    private String type;
    private String packageName;
    private int flags;
    private String identifier;
    private final Map<String, Object> extras = new HashMap<>();

    public Intent() { }

    public Intent(Context packageContext, Class<?> cls) { }

    public Intent(String action) { this.action = action; }

    public Intent(String action, Uri uri) {
        this.action = action;
        this.data = uri;
    }

    public Intent(android.content.Intent other) {
        if (other != null) {
            this.component = other.getComponent();
            this.data = other.getData();
            this.action = other.getAction();
            this.type = other.getType();
            this.packageName = other.getPackage();
            this.flags = other.getFlags();
            this.identifier = other.getIdentifier();
            this.extras.putAll(other.extras);
        }
    }

    public Intent setComponent(ComponentName component) { this.component = component; return this; }
    public Intent setClass(Context packageContext, Class<?> cls) { return this; }
    public Intent setClassName(Context packageContext, String className) { return this; }
    public Intent setClassName(String packageName, String className) { this.packageName = packageName; return this; }
    public Intent setPackage(String packageName) { this.packageName = packageName; return this; }
    public Intent setFlags(int flags) { this.flags = flags; return this; }
    public Intent addFlags(int flags) { this.flags |= flags; return this; }
    public Intent setIdentifier(String identifier) { this.identifier = identifier; return this; }

    public Intent setData(Uri data) { this.data = data; return this; }
    public Intent setAction(String action) { this.action = action; return this; }
    public Intent setType(String type) { this.type = type; return this; }
    public Intent setDataAndType(Uri data, String type) {
        this.data = data;
        this.type = type;
        return this;
    }

    public Intent putExtra(String name, String value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, int value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, boolean value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, byte value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, char value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, short value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, long value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, float value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, double value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, java.lang.CharSequence value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, android.os.Parcelable value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, android.os.Parcelable[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, java.io.Serializable value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, boolean[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, byte[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, short[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, char[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, int[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, long[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, float[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, double[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, String[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, java.lang.CharSequence[] value) { extras.put(name, value); return this; }
    public Intent putExtra(String name, android.os.Bundle value) { extras.put(name, value); return this; }

    public ComponentName getComponent() { return component; }
    public String getPackage() { return packageName; }
    public String getAction() { return action; }
    public Uri getData() { return data; }
    public String getType() { return type; }
    public int getFlags() { return flags; }
    public String getIdentifier() { return identifier; }

    public boolean hasExtra(String name) { return extras.containsKey(name); }

    public String getStringExtra(String name) {
        Object value = extras.get(name);
        return value instanceof String ? (String) value : null;
    }

    public java.lang.CharSequence getCharSequenceExtra(String name) {
        Object value = extras.get(name);
        return value instanceof java.lang.CharSequence ? (java.lang.CharSequence) value : null;
    }

    public int getIntExtra(String name, int defaultValue) {
        Object value = extras.get(name);
        return value instanceof Integer ? (Integer) value : defaultValue;
    }

    public boolean getBooleanExtra(String name, boolean defaultValue) {
        Object value = extras.get(name);
        return value instanceof Boolean ? (Boolean) value : defaultValue;
    }

    public long getLongExtra(String name, long defaultValue) {
        Object value = extras.get(name);
        return value instanceof Long ? (Long) value : defaultValue;
    }

    public double getDoubleExtra(String name, double defaultValue) {
        Object value = extras.get(name);
        return value instanceof Double ? (Double) value : defaultValue;
    }

    public android.os.Bundle getExtras() { return null; }
}
