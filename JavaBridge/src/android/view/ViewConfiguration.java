package android.view;

public class ViewConfiguration {
    public static int getTapTimeout() { return 100; }
    public static int getDoubleTapTimeout() { return 300; }
    public static int getLongPressTimeout() { return 500; }
    public static int getKeyRepeatTimeout() { return 400; }
    public static int getTouchSlop() { return 8; }
    public static int getMinimumFlingVelocity() { return 50; }
    public static int getMaximumFlingVelocity() { return 8000; }
    public static ViewConfiguration get(android.content.Context ctx) { return new ViewConfiguration(); }
}
