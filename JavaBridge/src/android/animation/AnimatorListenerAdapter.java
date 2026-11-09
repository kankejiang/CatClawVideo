package android.animation;

/** 桩：壳引用但 headless 用不到。 */
public class AnimatorListenerAdapter implements Animator.AnimatorListener {
    public void onAnimationStart(Animator a) { }
    public void onAnimationEnd(Animator a) { }
    public void onAnimationCancel(Animator a) { }
    public void onAnimationRepeat(Animator a) { }
}
