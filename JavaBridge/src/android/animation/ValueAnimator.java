package android.animation;

public class ValueAnimator extends Animator {
    public interface AnimatorUpdateListener {
        void onAnimationUpdate(ValueAnimator animation);
    }
    public static ValueAnimator ofFloat(float... values) { return new ValueAnimator(); }
    public static ValueAnimator ofInt(int... values) { return new ValueAnimator(); }
    public ValueAnimator setDuration(long d) { return this; }
    public ValueAnimator setInterpolator(TimeInterpolator i) { return this; }
    public void addUpdateListener(AnimatorUpdateListener l) { }
    public void start() { }
    public float getAnimatedFraction() { return 0f; }
    public Object getAnimatedValue() { return null; }
    public void cancel() { }
}
