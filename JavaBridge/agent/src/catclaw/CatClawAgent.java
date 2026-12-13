package catclaw;

import java.lang.instrument.ClassFileTransformer;
import java.lang.instrument.Instrumentation;
import java.security.ProtectionDomain;

import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;
import org.objectweb.asm.commons.AdviceAdapter;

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
        ClassWriter cw = new ClassWriter(cr, ClassWriter.COMPUTE_FRAMES) {
            @Override
            protected String getCommonSuperClass(String type1, String type2) {
                try {
                    ClassLoader cl = loader != null ? loader : ClassLoader.getSystemClassLoader();
                    Class<?> c1 = Class.forName(type1.replace('/', '.'), false, cl);
                    Class<?> c2 = Class.forName(type2.replace('/', '.'), false, cl);
                    if (c1.isAssignableFrom(c2)) return type1;
                    if (c2.isAssignableFrom(c1)) return type2;
                    if (c1.isInterface() || c2.isInterface()) return "java/lang/Object";
                    do {
                        c1 = c1.getSuperclass();
                    } while (c1 != null && !c1.isAssignableFrom(c2));
                    return c1 == null ? "java/lang/Object" : c1.getName().replace('.', '/');
                } catch (Throwable t) {
                    return "java/lang/Object";
                }
            }
        };
        ClassVisitor cv = new ClassVisitor(Opcodes.ASM9, cw) {
            @Override
            public MethodVisitor visitMethod(int access, String name, String desc,
                                             String signature, String[] exceptions) {
                MethodVisitor mv = super.visitMethod(access, name, desc, signature, exceptions);
                if (!targetMethod.equals(name)) return mv;
                return new AdviceAdapter(Opcodes.ASM9, mv, access, name, desc) {
                    @Override
                    protected void onMethodEnter() {
                        // System.err.println("[cloudc] arg0=" + String.valueOf(arg0))
                        visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                "Ljava/io/PrintStream;");
                        visitLdcInsn("[cloudc] " + name + desc + " arg0=");
                        visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "print", "(Ljava/lang/String;)V", false);
                        visitVarInsn(Opcodes.ALOAD, 0);
                        visitMethodInsn(Opcodes.INVOKESTATIC, "java/lang/String",
                                "valueOf", "(Ljava/lang/Object;)Ljava/lang/String;", false);
                        visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "println", "(Ljava/lang/String;)V", false);
                    }
                };
            }
        };
        cr.accept(cv, ClassReader.EXPAND_FRAMES);
        return cw.toByteArray();
    }
}
