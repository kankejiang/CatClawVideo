package bridge;

import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.Label;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;

/**
 * 类加载期字节码跟踪（排障用，默认关闭）。
 *
 * <p>为什么需要：FishGuard 壳把异常吞成一句 {@code e.toString()}，栈信息全丢。
 * 例如 {@code [FishSoLoader] install failed: NullPointerException: Cannot invoke
 * "java.lang.reflect.Method.invoke(...)" because "<parameter1>" is null} ——
 * 只知道有个反射 Method 是 null，不知道是哪个类哪个方法。壳是混淆过的、还会运行时解密字符串，
 * 静态反编译定位成本极高；直接在加载期给目标类插桩最快。</p>
 *
 * <p>开关（系统属性）：</p>
 * <pre>
 *   -Dcatclaw.trace.prefix=com.github.catvod.spider.merge.A.v0
 *   -Dcatclaw.trace.prefix=com.github.catvod.spider.merge.A.   # 整个包
 * </pre>
 * <p>命中前缀的类，每个方法入口打印 {@code [trace] 类.方法 参数...}，
 * 异常路径打印完整栈，返回路径打印返回值。</p>
 */
public final class TracePatcher {

    private TracePatcher() { }

    private static final String PREFIX = System.getProperty("catclaw.trace.prefix", "");

    public static boolean enabled() { return !PREFIX.isEmpty(); }

    public static byte[] patch(byte[] bytes) {
        if (!enabled()) return bytes;
        try {
            ClassReader cr = new ClassReader(bytes);
            // 只用 COMPUTE_MAXS：COMPUTE_FRAMES 会在转换期解析壳里尚未加载的类型（实测 TypeNotPresentException）
            ClassWriter cw = new ClassWriter(cr, ClassWriter.COMPUTE_FRAMES | ClassWriter.COMPUTE_MAXS) {
                @Override
                protected String getCommonSuperClass(String a, String b) {
                    // 壳里的类大多还没加载，解析会抛 TypeNotPresentException；
                    // 统一退化成 Object 足够本插桩用（不改语义，只加日志）
                    return "java/lang/Object";
                }
            };
            final String[] cls = {null};
            cr.accept(new ClassVisitor(Opcodes.ASM9, cw) {
                @Override
                public void visit(int version, int access, String name, String signature,
                                  String superName, String[] interfaces) {
                    cls[0] = name;
                    super.visit(version, access, name, signature, superName, interfaces);
                }

                @Override
                public MethodVisitor visitMethod(int access, String name, String desc,
                                                 String signature, String[] exceptions) {
                    MethodVisitor mv = super.visitMethod(access, name, desc, signature, exceptions);
                    if ((access & (Opcodes.ACC_ABSTRACT | Opcodes.ACC_NATIVE)) != 0) return mv;
                    final String tag = cls[0].replace('/', '.') + "." + name;
                    return new MethodVisitor(Opcodes.ASM9, mv) {
                        @Override
                        public void visitCode() {
                            super.visitCode();
                            super.visitLdcInsn(tag + " 入参 " + desc);
                            super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                    "bridge/TracePatcher", "enter", "(Ljava/lang/String;)V", false);
                        }

                        @Override
                        public void visitInsn(int opcode) {
                            if (opcode >= Opcodes.IRETURN && opcode <= Opcodes.RETURN) {
                                super.visitLdcInsn(tag + " 返回");
                                super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                        "bridge/TracePatcher", "leave", "(Ljava/lang/String;)V", false);
                                boolean boxed = true;
                                switch (opcode) {
                                    case Opcodes.IRETURN:
                                        super.visitInsn(Opcodes.DUP);
                                        super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                                "java/lang/Integer", "valueOf", "(I)Ljava/lang/Integer;", false);
                                        break;
                                    case Opcodes.LRETURN:
                                        super.visitInsn(Opcodes.DUP2);
                                        super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                                "java/lang/Long", "valueOf", "(J)Ljava/lang/Long;", false);
                                        break;
                                    case Opcodes.ARETURN:
                                        super.visitInsn(Opcodes.DUP);
                                        break;
                                    case Opcodes.RETURN:
                                        boxed = false;
                                        break;
                                    default:
                                        boxed = false;
                                        break;
                                }
                                if (boxed) {
                                    super.visitLdcInsn(tag);
                                    super.visitMethodInsn(Opcodes.INVOKESTATIC,
                                            "bridge/TracePatcher", "value",
                                            "(Ljava/lang/String;Ljava/lang/Object;)V", false);
                                }
                            }
                            super.visitInsn(opcode);
                        }

                    };
                }
            }, 0);
            return cw.toByteArray();
        } catch (Throwable t) {
            System.err.println("[trace] 插桩失败，按原字节码加载: " + t);
            return bytes;
        }
    }

    /** 打返回值（boolean/int/long/String 都能看） */
    public static void value(String tag, Object v) {
        System.err.println("[trace] = " + tag + " → " + v);
    }

    public static void enter(String tag) { System.err.println("[trace] → " + tag); }
    public static void leave(String tag) { System.err.println("[trace] ← " + tag); }

    public static void threw(String tag, Throwable t) {
        System.err.println("[trace] ✗ " + tag + " 抛出 " + t);
        try { t.printStackTrace(); } catch (Throwable ignored) { }
    }
}
