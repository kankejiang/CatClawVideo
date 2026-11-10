package bridge;

import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;

/**
 * 只打印参数的轻量插桩（安全版）。
 *
 * <p>为什么单独做一个：对壳的类做"打印返回值"那种栈变换插桩会让类加载失败（实测 site not loaded）。
 * 但**只在方法入口打印局部变量**（把已有的参数 load 出来再传给日志方法）不改变栈净效果，
 * 也就不会破坏字节码校验 —— 这是能安全看到壳内部行为的唯一方式。</p>
 *
 * <p>开关：<code>-Dcatclaw.logargs=类前缀</code>，例如 <code>moyu.fucking</code>。</p>
 */
public final class ArgLogger {

    private ArgLogger() { }

    private static final String PREFIX = decode(System.getProperty("catclaw.logargs", ""));
    private static final String METHODS = decode(System.getProperty("catclaw.logmethods", ""));
    private static final String RET = decode(System.getProperty("catclaw.logret", ""));
    /** -Dcatclaw.nullbool=<类名>：该类的引用型返回若为 null，改成 Boolean.FALSE（壳把 n(int) 当布尔用）。 */
    private static final String NULLBOOL = decode(System.getProperty("catclaw.nullbool", ""));
    /** -Dcatclaw.logthrow=<类名>：把该类里每条 ATHROW 的异常打出来（不用装 try/catch，不碰栈帧）。 */
    private static final String THROW = decode(System.getProperty("catclaw.logthrow", ""));
    /** -Dcatclaw.logjson=<类名前缀>：把该类里每次 new JSONObject(String) 的入参打出来。 */
    private static final String LOGJSON = decode(System.getProperty("catclaw.logjson", ""));
    /** -Dcatclaw.log2=<类名前缀>：记录 (Object,Object)Z 这类两参比较的入参与结果。 */
    private static final String LOG2 = decode(System.getProperty("catclaw.log2", ""));
    public static boolean wants2(String className) {
        return !LOG2.isEmpty() && className.startsWith(LOG2);
    }
    public static boolean wantsJson(String className) {
        return !LOGJSON.isEmpty() && className.startsWith(LOGJSON);
    }
    public static boolean wantsThrow(String className) {
        return !THROW.isEmpty() && className.startsWith(THROW);
    }
    public static boolean wantsNullBool(String className) {
        return !NULLBOOL.isEmpty() && className.startsWith(NULLBOOL);
    }
    public static boolean wantsRet(String className) { return !RET.isEmpty() && className.startsWith(RET); }

    /** 类名里有非 ASCII 字符时用 b64:<base64(UTF-8)> 传，避免 JVM 属性的平台编码破坏。 */
    private static String decode(String v) {
        if (v != null && v.startsWith("b64:")) {
            try {
                return new String(java.util.Base64.getDecoder().decode(v.substring(4)),
                        java.nio.charset.StandardCharsets.UTF_8);
            } catch (Throwable ignored) { }
        }
        return v;
    }

    public static boolean enabled() {
        return !PREFIX.isEmpty() || !METHODS.isEmpty() || !RET.isEmpty()
                || !NULLBOOL.isEmpty() || !THROW.isEmpty() || !LOGJSON.isEmpty() || !LOG2.isEmpty();
    }

    /** 只打方法名的模式（-Dcatclaw.logmethods）：完全不碰栈，最安全。 */
    public static boolean wantsMethods(String className) {
        return !METHODS.isEmpty() && className.startsWith(METHODS);
    }

    public static boolean wants(String className) {
        return (!PREFIX.isEmpty() && className.startsWith(PREFIX)) || wantsMethods(className)
                || wantsRet(className) || wantsNullBool(className) || wantsThrow(className)
                || wantsJson(className) || wants2(className);
    }

    public static byte[] patch(byte[] bytes) {
        try {
            ClassReader cr = new ClassReader(bytes);
            String cn0 = cr.getClassName();
            if (enabled() && wants(cn0.replace('/', '.'))) {
                System.err.println("[patch] 命中 " + cn0.replace('/', '.')
                        + " ret=" + wantsRet(cn0.replace('/', '.')));
            }
            ClassWriter cw = new ClassWriter(cr, ClassWriter.COMPUTE_MAXS) {
                @Override
                protected String getCommonSuperClass(String a, String b) { return "java/lang/Object"; }
            };
            final String[] cls = {null};
            cr.accept(new ClassVisitor(Opcodes.ASM9, cw) {
                @Override public void visit(int v, int a, String n, String s, String sn, String[] itf) {
                    cls[0] = n;
                    super.visit(v, a, n, s, sn, itf);
                }

                @Override public MethodVisitor visitMethod(int access, String name, String desc,
                                                           String sig, String[] ex) {
                    MethodVisitor mv = super.visitMethod(access, name, desc, sig, ex);
                    if ((access & (Opcodes.ACC_ABSTRACT | Opcodes.ACC_NATIVE)) != 0) return mv;
                    final String tag = (cls[0] == null ? "?" : cls[0].replace('/', '.')) + "." + name + desc;
                    final boolean isStatic = (access & Opcodes.ACC_STATIC) != 0;
                    if (wantsRet(cls[0] == null ? "" : cls[0].replace('/', '.'))) {
                        final boolean isStaticR = isStatic;
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitInsn(int op) {
                                if (op == Opcodes.ARETURN) {
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag);
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRet", "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                                } else if (op == Opcodes.IRETURN) {
                                    // 第五次插桩顺序/覆盖面修正：原来只记 ARETURN，
                                    // 于是 boolean/int 返回值（例如 FishCrypto.i 的判定）一直看不见。
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag);
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRetInt", "(Ljava/lang/String;I)V", false);
                                }
                                super.visitInsn(op);
                            }
                        };
                    }
                    // 只在"第一个参数是 int"时打印；带第二个 Object 参数的把值也带上
                    final boolean firstInt = desc.length() > 1 && desc.charAt(1) == 'I';
                    final boolean nameOnly = wantsMethods(cls[0] == null ? "" : cls[0].replace('/', '.'));
                    if (nameOnly) {
                        final boolean throwableArg = desc.startsWith("(Ljava/lang/Throwable;");
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitCode() {
                                super.visitCode();
                                super.visitLdcInsn(tag);
                                super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                        "bridge/ArgLogger", "enter", "(Ljava/lang/String;)V", false);
                                if (throwableArg) {
                                    super.visitVarInsn(Opcodes.ALOAD, isStatic ? 0 : 1);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                            "bridge/ArgLogger", "logThrow", "(Ljava/lang/Object;)V", false);
                                }
                            }
                        };
                    }
                    final boolean secondObj = desc.startsWith("(ILjava/lang/Object;")
                            || desc.startsWith("(ILjava/lang/String;");
                    if (wants2(cls[0] == null ? "" : cls[0].replace('/', '.'))
                            && desc.startsWith("(Ljava/lang/Object;Ljava/lang/Object;")) {
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitCode() {
                                super.visitCode();
                                super.visitLdcInsn(tag);
                                super.visitVarInsn(Opcodes.ALOAD, isStatic ? 0 : 1);
                                super.visitVarInsn(Opcodes.ALOAD, isStatic ? 1 : 2);
                                super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                        "log2", "(Ljava/lang/String;Ljava/lang/Object;Ljava/lang/Object;)V", false);
                            }
                            @Override public void visitInsn(int op) {
                                if (op == Opcodes.IRETURN) {
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag);
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRetInt", "(Ljava/lang/String;I)V", false);
                                }
                                super.visitInsn(op);
                            }
                        };
                    }
                    // 单对象参数的第一个参数：用于定位「壳在反射查找哪个类」
                    final boolean firstObj = desc.length() > 2 && desc.charAt(1) == 'L'
                            && !desc.startsWith("(Ljava/lang/Throwable;");
                    // 5 个对象参数：专用日志（方法查找器）
                    if (desc.startsWith("(Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;)")
                            || desc.startsWith("(Ljava/lang/String;[Ljava/lang/reflect/Method;Ljava/lang/String;Ljava/lang/String;")) {
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitCode() {
                                super.visitCode();
                                super.visitLdcInsn(tag);
                                int base0 = isStatic ? 0 : 1;
                                for (int k = 0; k < 5; k++) super.visitVarInsn(Opcodes.ALOAD, base0 + k);
                                super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger", "logObj5",
                                        "(Ljava/lang/String;Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/Object;)V", false);
                            }
                            @Override public void visitInsn(int op) {
                                if (op == Opcodes.ARETURN) {
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag + ":ret");
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRet", "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                                }
                                super.visitInsn(op);
                            }
                        };
                    }
                    if (firstObj) {
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitCode() {
                                super.visitCode();
                                super.visitLdcInsn(tag);
                                super.visitVarInsn(Opcodes.ALOAD, isStatic ? 0 : 1);
                                super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                        "bridge/ArgLogger", "logObj", "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                            }
                        };
                    }
                    if (wantsJson(cls[0] == null ? "" : cls[0].replace('/', '.'))) {
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitMethodInsn(int op, String owner, String name, String desc, boolean itf) {
                                if ("org/json/JSONObject".equals(owner) && "<init>".equals(name)
                                        && "(Ljava/lang/String;)V".equals(desc)) {
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag + " ←JSON");
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRet", "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                                }
                                super.visitMethodInsn(op, owner, name, desc, itf);
                            }
                        };
                    }
                    if (wantsThrow(cls[0] == null ? "" : cls[0].replace('/', '.'))) {
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitInsn(int op) {
                                if (op == Opcodes.ATHROW) {
                                    super.visitInsn(Opcodes.DUP);
                                    super.visitLdcInsn(tag);
                                    super.visitInsn(Opcodes.SWAP);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC, "bridge/ArgLogger",
                                            "logRet", "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                                }
                                super.visitInsn(op);
                            }
                        };
                    }
                    if (wantsNullBool(cls[0] == null ? "" : cls[0].replace('/', '.'))) {
                        // 返回值是引用型且为 null 时，换成 Boolean.FALSE。
                        // 背景：壳调用 moyu 的 n(int) 后直接 .booleanValue()，
                        // 一旦解析不出就 NPE，把整条初始化链路打断。
                        return new MethodVisitor(Opcodes.ASM9, mv) {
                            @Override public void visitInsn(int op) {
                                if (op == Opcodes.ARETURN) {
                                    super.visitInsn(Opcodes.DUP);
                                    org.objectweb.asm.Label keep = new org.objectweb.asm.Label();
                                    super.visitJumpInsn(Opcodes.IFNONNULL, keep);
                                    super.visitInsn(Opcodes.POP);
                                    super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/Boolean", "FALSE",
                                            "Ljava/lang/Boolean;");
                                    super.visitLabel(keep);
                                }
                                super.visitInsn(op);
                            }
                        };
                    }
                    if (!firstInt) return mv;
                    return new MethodVisitor(Opcodes.ASM9, mv) {
                        @Override public void visitCode() {
                            super.visitCode();
                            super.visitLdcInsn(tag);
                            super.visitVarInsn(Opcodes.ILOAD, isStatic ? 0 : 1);
                            if (secondObj) {
                                super.visitVarInsn(Opcodes.ALOAD, isStatic ? 1 : 2);
                                super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                        "bridge/ArgLogger", "log2",
                                        "(Ljava/lang/String;ILjava/lang/Object;)V", false);
                            } else {
                                super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                        "bridge/ArgLogger", "log", "(Ljava/lang/String;I)V", false);
                            }
                        }
                    };
                }
            }, 0);
            return cw.toByteArray();
        } catch (Throwable t) {
            System.err.println("[args] 插桩失败，按原类加载: " + t);
            return bytes;
        }
    }

    public static void log2(String tag, int v, Object o) {
        String s = String.valueOf(o);
        if (s.length() > 220) s = s.substring(0, 220) + "…";
        System.err.println("[args] " + tag + " ← " + v + " = " + s);
    }

    /** 把传进来的 Throwable 打全栈（壳的 endHostEntry 会带出真正的失败原因）。 */
    public static void logThrow(Object t) {
        if (t instanceof Throwable) {
            System.err.println("[throw] 宿主入口异常：");
            ((Throwable) t).printStackTrace();
        } else {
            System.err.println("[throw] 非异常参数: " + t);
        }
    }

    /** 记录“单对象参数”的实际类型（用于定位壳在反射查找哪个类）。 */
    public static void logObj(String tag, Object o) {
        String th = Thread.currentThread().getName();
        String c = (o == null) ? "null" : o.getClass().getName();
        String s = String.valueOf(o);
        if (s.length() > 120) s = s.substring(0, 120) + "…";
        System.err.println("[args@" + th + "] " + tag + " ← " + c + " : " + s);
        if (o == null) {
            StackTraceElement[] st = new Throwable().getStackTrace();
            for (int i = 1; i < Math.min(6, st.length); i++)
                System.err.println("      null 来自 " + st[i]);
        }
    }

    /** 记录方法返回值（数组打长度、对象打类型），用于定位“返回空”的查找。 */
    public static void logRet(String tag, Object v) {
        String th = Thread.currentThread().getName();
        String d;
        if (v == null) d = "null";
        else if (v.getClass().isArray()) d = "array[" + java.lang.reflect.Array.getLength(v) + "]";
        else d = String.valueOf(v).substring(0, Math.min(90, String.valueOf(v).length()));
        System.err.println("[ret@" + th + "] " + tag + " = " + d);
    }

    /** 记录 5 个对象参数（方法查找器就是这形态）。 */
    public static void logRetInt(String tag, int v) {
        System.err.println("[cmp-ret@" + Thread.currentThread().getName() + "] " + tag + " = " + v);
    }

    public static void log2(String tag, Object a, Object b) {
        System.err.println("[cmp@" + Thread.currentThread().getName() + "] " + tag + " | " + a + " | " + b);
    }

    public static void logObj5(String tag, Object a, Object b, Object c, Object d, Object e) {
        String th = Thread.currentThread().getName();
        System.err.println("[args5@" + th + "] " + tag
                + " | " + brief(a) + " | " + brief(b) + " | " + brief(c) + " | " + brief(d) + " | " + brief(e));
    }

    private static String brief(Object o) {
        if (o == null) return "null";
        if (o.getClass().isArray()) {
            int n = java.lang.reflect.Array.getLength(o);
            StringBuilder sb = new StringBuilder("array[" + n + "]{");
            for (int i = 0; i < Math.min(n, 4); i++) sb.append(java.lang.reflect.Array.get(o, i)).append(i + 1 < Math.min(n, 4) ? "," : "");
            return sb.append("}").toString();
        }
        String s = String.valueOf(o);
        if (s.length() > 70) s = s.substring(0, 70) + "…";
        return s;
    }

    public static void enter(String tag) {
        System.err.println("[m] " + tag);
    }

    public static void log(String tag, int v) {
        System.err.println("[args] " + tag + " ← " + v);
    }
}
