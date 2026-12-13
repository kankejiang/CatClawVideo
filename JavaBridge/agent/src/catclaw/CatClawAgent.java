package catclaw;

import java.lang.instrument.ClassFileTransformer;
import java.lang.instrument.Instrumentation;
import java.security.ProtectionDomain;

import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;

/**
 * 诊断用 Java Agent：在 FishGuard 系 spider 的网盘解析方法入口打印入参。
 *
 * <p>背景：FishGuard 加固站的 detailContent 元数据完整但 vod_play_url 恒空。
 * 静态分析确认链路是</p>
 * <pre>
 *   Wogg.$host$ → Cloud.a/b → Cloud.c(List) → AppUn.x → ...
 * </pre>
 * <p>但 61 个调用里找不到任何 HTTP，TLS 日志也确认没有请求网盘 API。怀疑
 * Cloud.c 收到的 List 里根本没有网盘链接（上游提取失败），需要直接看这个入参。</p>
 *
 * <p>为什么用 agent 而不是改 dex：jar 里的 dex 是加密的，运行时才由 FishGuard
 * so 解壳出来，改源 dex 不会生效；而 agent 的 ClassFileTransformer 拦的是
 * 最终加载的字节码，解壳后的类也一样会被拦到。</p>
 *
 * <p>开关：JVM 参数 {@code -javaagent:<path>}。类名通过 agent 参数指定，
 * 形如 {@code -javaagent:xxx.jar=com/github/catvod/spider/Cloud#c}（默认就是它）。</p>
 */
public class CatClawAgent {

    private static String targetClass = "com/github/catvod/spider/Cloud";
    private static String targetMethod = "c";

    public static void premain(String args, Instrumentation inst) {
        if (args != null && !args.isEmpty()) {
            String[] parts = args.split("#", 2);
            if (parts.length >= 1 && !parts[0].isEmpty()) targetClass = parts[0].replace('.', '/');
            if (parts.length == 2 && !parts[1].isEmpty()) targetMethod = parts[1];
        }
        System.err.println("[agent] 已加载，监听 " + targetClass + "#" + targetMethod);
        inst.addTransformer(new ClassFileTransformer() {
            @Override
            public byte[] transform(ClassLoader loader, String className, Class<?> classBeingRedefined,
                                    ProtectionDomain protectionDomain, byte[] classfileBuffer) {
                if (!targetClass.equals(className)) return null;
                try {
                    byte[] out = instrument(classfileBuffer, loader);
                    System.err.println("[agent] 已注入 " + className + "（loader="
                            + (loader == null ? "bootstrap" : loader.getClass().getName()) + "）");
                    return out;
                } catch (Throwable t) {
                    System.err.println("[agent] 注入失败 " + className + ": " + t);
                    t.printStackTrace();
                    return null;
                }
            }
        });
    }

    private static byte[] instrument(byte[] bytes, ClassLoader loader) {
        ClassReader cr = new ClassReader(bytes);
        // AdviceAdapter 是 ASM 专门为「在方法入口/出口插桩」写的适配器，它会自己
        // 维护 StackMapTable 的偏移，比手写 visitCode 稳。Cloud 类异常处理器很多，
        // 用 COMPUTE_FRAMES 会 NegativeArraySizeException，这里配 EXPAND_FRAMES +
        // COMPUTE_MAXS。
        // 关键：ClassWriter(cr, 0) 保留原 StackMapTable，ClassReader.accept(cv, 0)
        // 不展开帧 —— visitFrame 回调里的偏移由 MethodWriter 按**当前实际指令偏移**
        // 重新计算，所以入口插指令不会破坏原有帧。
        //
        // 之前失败的原因：
        //   - COMPUTE_MAXS / COMPUTE_FRAMES 会用类型推断重算，Cloud 是 dex2jar 产物，
        //     类型信息不完整 → VerifyError / NegativeArraySizeException
        //   - AdviceAdapter 的 LocalVariablesSorter 会重排局部变量表，破坏 visitFrame
        //     传下来的 locals 描述
        // 现在：纯 MethodVisitor，只 visitCode 插指令 + visitMaxs 加栈余量，不动 locals。
        ClassWriter cw = new ClassWriter(cr, 0);
        ClassVisitor cv = new ClassVisitor(Opcodes.ASM9, cw) {
            @Override
            public MethodVisitor visitMethod(int access, String name, String desc,
                                             String signature, String[] exceptions) {
                MethodVisitor mv = super.visitMethod(access, name, desc, signature, exceptions);
                if (!targetMethod.equals(name)) return mv;
                return new MethodVisitor(Opcodes.ASM9, mv) {
                    @Override
                    public void visitCode() {
                        super.visitCode();
                        // System.err.println("[cloudc] <name><desc> arg0=" + String.valueOf(arg0))
                        super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                "Ljava/io/PrintStream;");
                        super.visitLdcInsn("[cloudc] " + name + desc + " arg0=");
                        super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "print", "(Ljava/lang/String;)V", false);
                        super.visitVarInsn(Opcodes.ALOAD, 0);
                        super.visitMethodInsn(Opcodes.INVOKESTATIC, "java/lang/String",
                                "valueOf", "(Ljava/lang/Object;)Ljava/lang/String;", false);
                        super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "println", "(Ljava/lang/String;)V", false);
                    }

                    @Override
                    public void visitMaxs(int maxStack, int maxLocals) {
                        // 插的 5 条指令最多占 2 个操作数栈槽
                        super.visitMaxs(maxStack + 6, maxLocals);
                    }
                };
            }
        };
        // ★ Cloud.class 是 major version 50（Java 6），dex2jar 给它塞了一份
        //   StackMapTable。三种玩法都试过：
        //     - SKIP_FRAMES   → 输出无帧，但 JVM 对这个类的字节码做类型推断会失败，
        //                       回退到帧模式后报 "Expecting a stackmap frame"
        //     - accept(cv,0)  → 压缩格式的帧原样转发，ClassWriter 重新压缩时偏移算错
        //     - COMPUTE_FRAMES→ Frame.merge 直接算不出（类型信息不完整）
        //   现在用 EXPAND_FRAMES：ClassReader 把压缩帧展开成**完整**的
        //   locals/stack 状态（F_NEW）再回调，ClassWriter 拿到完整状态就能按新偏移
        //   正确重压。前提是局部变量表不能变——所以这里不用 LocalVariablesSorter
        //   （AdviceAdapter 的父类会重排 locals，是之前失败的直接原因）。
        cr.accept(cv, ClassReader.EXPAND_FRAMES);
        return cw.toByteArray();
    }
}
