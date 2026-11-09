package android.security.keystore;

import java.security.spec.AlgorithmParameterSpec;

/** 桩：Keystore 参数（headless 用不到）。 */
public class KeyGenParameterSpec implements AlgorithmParameterSpec {
    public static final int PURPOSE_ENCRYPT = 1;
    public static final int PURPOSE_DECRYPT = 2;
    public static final int PURPOSE_SIGN = 4;
    public static final int PURPOSE_VERIFY = 8;

    private KeyGenParameterSpec() { }

    public String getKeystoreAlias() { return null; }

    public static final class Builder {
        public Builder(String keystoreAlias, int purposes) { }
        public Builder setEncryptionPaddings(String... paddings) { return this; }
        public Builder setSignaturePaddings(String... paddings) { return this; }
        public Builder setBlockModes(String... modes) { return this; }
        public Builder setKeySize(int keySize) { return this; }
        public Builder setUserAuthenticationRequired(boolean required) { return this; }
        public KeyGenParameterSpec build() { return new KeyGenParameterSpec(); }
    }
}
