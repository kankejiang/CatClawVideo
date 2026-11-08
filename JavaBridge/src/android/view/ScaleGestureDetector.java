package android.view;

public class ScaleGestureDetector {
    public interface OnScaleGestureListener {
        boolean onScale(ScaleGestureDetector detector);
        boolean onScaleBegin(ScaleGestureDetector detector);
        void onScaleEnd(ScaleGestureDetector detector);
    }
    public ScaleGestureDetector(OnScaleGestureListener listener) { }
    public boolean onTouchEvent(android.view.MotionEvent ev) { return false; }
    public float getScaleFactor() { return 1f; }
    public boolean isInProgress() { return false; }
    public float getFocusX() { return 0f; }
    public float getFocusY() { return 0f; }
}
