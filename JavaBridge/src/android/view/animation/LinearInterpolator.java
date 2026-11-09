package android.view.animation;

/** 桩：线性插值器。 */
public class LinearInterpolator implements Interpolator {
    public LinearInterpolator() { }
    public float getInterpolation(float input) { return input; }
}
