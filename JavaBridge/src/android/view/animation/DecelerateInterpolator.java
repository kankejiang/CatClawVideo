package android.view.animation;

/** 桩：减速插值器。 */
public class DecelerateInterpolator implements Interpolator {
    public DecelerateInterpolator() { }
    public DecelerateInterpolator(float factor) { }
    public float getInterpolation(float input) { return 1 - (1 - input) * (1 - input); }
}
