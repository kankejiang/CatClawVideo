package android.view.animation;

/** 桩：加速插值器。 */
public class AccelerateInterpolator implements Interpolator {
    private final float factor;
    public AccelerateInterpolator() { this.factor = 1.0f; }
    public AccelerateInterpolator(float factor) { this.factor = factor; }
    public float getInterpolation(float input) { return input * input; }
}
