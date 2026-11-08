package android.view;

public class KeyEvent extends InputEvent {
    // ── 自动补齐：jar 引用到但桩缺失的成员（android-33 签名，空实现）──
    public int getAction() { return 0; }
    public int getRepeatCount() { return 0; }

    public interface Callback {
        boolean onKeyDown(int keyCode, KeyEvent event);
        boolean onKeyLongPress(int keyCode, KeyEvent event);
        boolean onKeyUp(int keyCode, KeyEvent event);
        boolean onKeyMultiple(int keyCode, int repeatCount, KeyEvent event);
    }
}
