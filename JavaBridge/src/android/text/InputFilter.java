package android.text;

/** android.text.InputFilter 桩（TextView.setFilters 签名引用）。 */
public interface InputFilter {
    CharSequence filter(CharSequence source, int start, int end, android.text.Spanned dest, int dstart, int dend);

    /** 桩：长度过滤器。 */
    public static class LengthFilter implements InputFilter {
        private final int mMax;
        public LengthFilter(int max) { this.mMax = max; }
        public CharSequence filter(CharSequence src, int start, int end, android.text.Spanned dest, int dstart, int dend) {
            return src;
        }
    }

}
