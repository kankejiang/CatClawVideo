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

    private static final String PREFIX = System.getProperty("catclaw.logargs", "");
    private static final String METHODS = System.getProperty("catclaw.logmethods", "");

    public static boolean enabled() { return !PREFIX.isEmpty() || !METHODS.isEmpty(); }

    /** 只打方法名的模式（-Dcatclaw.logmethods）：完全不碰栈，最安全。 */
    public static boolean wantsMethods(String className) {
        return !METHODS.isEmpty() && className.startsWith(METHODS);
    }

    public static boolean wants(String className) {
        return (!PREFIX.isEmpty() && className.startsWith(PREFIX)) || wantsMethods(className);
    }

    public static byte[] patch(byte[] bytes) {
        try {
            ClassReader cr = new ClassReader(bytes);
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

    public static void enter(String tag) {
        System.err.println("[m] " + tag);
    }

    public static void log(String tag, int v) {
        System.err.println("[args] " + tag + " ← " + v);
    }
}
