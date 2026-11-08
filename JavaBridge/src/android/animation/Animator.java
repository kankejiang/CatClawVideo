package android.animation;
public abstract class Animator {
    public interface AnimatorListener {
        void onAnimationStart(Animator animation);
        void onAnimationEnd(Animator animation);
        void onAnimationCancel(Animator animation);
        void onAnimationRepeat(Animator animation);
    }
    public void start() { }
    public void cancel() { }
    public long getDuration() { return 0; }
    public Animator setDuration(long duration) { return this; }
    public void addListener(AnimatorListener listener) { }
}
