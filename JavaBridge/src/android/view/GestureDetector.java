package android.view;

public class GestureDetector {
    public interface OnGestureListener {
        boolean onDown(android.view.MotionEvent e);
        void onShowPress(android.view.MotionEvent e);
        boolean onSingleTapUp(android.view.MotionEvent e);
        boolean onScroll(android.view.MotionEvent e1, android.view.MotionEvent e2, float dx, float dy);
        void onLongPress(android.view.MotionEvent e);
        boolean onFling(android.view.MotionEvent e1, android.view.MotionEvent e2, float vx, float vy);
    }
    public GestureDetector(OnGestureListener listener) { }
    public boolean onTouchEvent(android.view.MotionEvent ev) { return false; }
}
