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
 * 诊断用 Java Agent：在指定方法入口打印某个 String 参数。
 *
 * <p>开关：{@code -javaagent:<path>=<class>#<method>#<argIndex>}，多个目标用逗号分隔。
 * 例：{@code -javaagent:catclaw-agent.jar=okhttp3/Request\$Builder#url#1} 打印所有 OkHttp 请求 URL。</p>
 *
 * <p>专为壳的网盘解析链设计：FishGuard 的 jar 里 dex 是加密的，运行时才解壳；
 * agent 的 transformer 拦的是最终加载的字节码，解壳后的类同样能拦到，且不需要改源 dex。</p>
 *
 * <p>插桩策略（多次试错后的结论，别再改）：
 * <ul>
 *   <li>ClassWriter(cr, 0)：保留原 StackMapTable，不重算</li>
 *   <li>ClassReader.accept(cv, EXPAND_FRAMES)：压缩帧展开成完整状态再回调，
 *       ClassWriter 才能按新偏移正确重压</li>
 *   <li>纯 MethodVisitor，不动局部变量表（不用 LocalVariablesSorter / AdviceAdapter，
 *       它们会重排 locals，破坏 visitFrame）</li>
 * </ul></p>
 */
public class CatClawAgent {

    private static String[][] targets = {{"okhttp3/Request$Builder", "url", "1"}};

    public static void premain(String args, Instrumentation inst) {
        if (args != null && !args.trim().isEmpty()) {
            String[] parts = args.split(",");
            targets = new String[parts.length][];
            for (int i = 0; i < parts.length; i++) {
                String[] f = parts[i].split("#");
                targets[i] = new String[]{
                        f[0],
                        f.length > 1 ? f[1] : "run",
                        f.length > 2 ? f[2] : "1"
                };
            }
        }
        StringBuilder sb = new StringBuilder();
        for (String[] t : targets) sb.append(t[0]).append('#').append(t[1]).append(' ');
        System.err.println("[agent] 已加载，监听 " + sb);
        inst.addTransformer(new ClassFileTransformer() {
            @Override
            public byte[] transform(ClassLoader loader, String className, Class<?> classBeingRedefined,
                                    ProtectionDomain protectionDomain, byte[] classfileBuffer) {
                String method = null, argIdx = null;
                for (String[] t : targets) {
                    if (t[0].equals(className)) {
                        method = t[1];
                        argIdx = t[2];
                        break;
                    }
                }
                if (method == null) return null;
                try {
                    byte[] out = instrument(classfileBuffer, method, Integer.parseInt(argIdx));
                    System.err.println("[agent] 已注入 " + className + "#" + method
                            + "（loader=" + (loader == null ? "bootstrap" : loader.getClass().getName()) + "）");
                    return out;
                } catch (Throwable t) {
                    System.err.println("[agent] 注入失败 " + className + "#" + method + ": " + t);
                    return null;
                }
            }
        });
    }

    private static byte[] instrument(byte[] bytes, String method, int argIndex) {
        ClassReader cr = new ClassReader(bytes);
        ClassWriter cw = new ClassWriter(cr, 0);
        ClassVisitor cv = new ClassVisitor(Opcodes.ASM9, cw) {
            @Override
            public MethodVisitor visitMethod(int access, String name, String desc,
                                             String signature, String[] exceptions) {
                MethodVisitor mv = super.visitMethod(access, name, desc, signature, exceptions);
                if (!method.equals(name)) return mv;
                // 静态方法不占 slot 0；这里只处理实例方法（壳的请求构造都是实例方法）
                final boolean hasThis = (access & Opcodes.ACC_STATIC) == 0;
                final int slot = argIndex + (hasThis ? 1 : 0);
                return new MethodVisitor(Opcodes.ASM9, mv) {
                    @Override
                    public void visitCode() {
                        super.visitCode();
                        // System.err.println("[traced] #<idx> <name><desc> arg=" + String.valueOf(argN));
                        super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                "Ljava/io/PrintStream;");
                        super.visitLdcInsn("[traced] " + name + desc + " #" + argIndex + "=");
                        super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "print", "(Ljava/lang/String;)V", false);
                        super.visitVarInsn(Opcodes.ALOAD, slot);
                        super.visitMethodInsn(Opcodes.INVOKESTATIC, "java/lang/String",
                                "valueOf", "(Ljava/lang/Object;)Ljava/lang/String;", false);
                        super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "println", "(Ljava/lang/String;)V", false);
                    }

                    @Override
                    public void visitMaxs(int maxStack, int maxLocals) {
                        super.visitMaxs(maxStack + 4, maxLocals);
                    }
                };
            }
        };
        cr.accept(cv, ClassReader.EXPAND_FRAMES);
        return cw.toByteArray();
    }
}
