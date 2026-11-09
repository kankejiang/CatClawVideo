package android.widget;

import android.content.Context;

/** 桩：RelativeLayout（headless 只当普通容器）。 */
public class RelativeLayout extends android.view.ViewGroup {
    public RelativeLayout(Context c) { super(c); }

    public static class LayoutParams extends android.view.ViewGroup.LayoutParams {
        public static final int ALIGN_PARENT_TOP = -1;
        public static final int CENTER_IN_PARENT = -1;
        public LayoutParams(int w, int h) { super(w, h); }
        public void addRule(int verb) { }
        public void addRule(int verb, int subject) { }
    }
}
