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
 * 诊断用 Java Agent：在指定方法入口打印某个参数，或在出口打印返回值。
 *
 * <p>开关：{@code -javaagent:<path>=<class>#<method>#<argIndex>[,更多]}。
 * argIndex 是 <b>0 基的参数序号</b>（不含 this）；写 {@code exit} 表示打印返回值。例：</p>
 * <pre>
 *   okhttp3/Request$Builder#url#0,okhttp3/ResponseBody#string#exit
 * </pre>
 *
 * <p>专为壳的网盘解析链设计：FishGuard 的 jar 里 dex 是加密的，运行时才解壳；
 * agent 的 transformer 拦的是最终加载的字节码，解壳后的类同样能拦到。</p>
 *
 * <p>插桩策略（多次试错后的结论，别再改）：
 * <ul>
 *   <li>ClassWriter(cr, 0)：保留原 StackMapTable，不重算</li>
 *   <li>ClassReader.accept(cv, EXPAND_FRAMES)：压缩帧展开成完整状态再回调</li>
 *   <li>纯 MethodVisitor，不动局部变量表</li>
 *   <li>只能对 <b>JDK/第三方库的、帧完整的类</b>（okhttp3 等）插桩；对 dex2jar 产物
 *       （major 50、帧不完整）插桩会 VerifyError</li>
 *   <li>println 需要接收者：print 已消耗掉 System.err，必须重新 GETSTATIC</li>
 *   <li>出口打印用 DUP + GETSTATIC + SWAP + println，保持原返回值在栈顶</li>
 * </ul></p>
 */
public class CatClawAgent {

    private static String[][] targets = {{"okhttp3/Request$Builder", "url", "0"}};

    public static void premain(String args, Instrumentation inst) {
        if (args != null && !args.trim().isEmpty()) {
            String[] parts = args.split(",");
            targets = new String[parts.length][];
            for (int i = 0; i < parts.length; i++) {
                String[] f = parts[i].split("#");
                targets[i] = new String[]{
                        f[0],
                        f.length > 1 ? f[1] : "run",
                        f.length > 2 ? f[2] : "0"
                };
            }
        }
        StringBuilder sb = new StringBuilder();
        for (String[] t : targets) sb.append(t[0]).append('#').append(t[1]).append('#').append(t[2]).append(' ');
        System.err.println("[agent] 已加载，监听 " + sb);
        inst.addTransformer(new ClassFileTransformer() {
            @Override
            public byte[] transform(ClassLoader loader, String className, Class<?> classBeingRedefined,
                                    ProtectionDomain protectionDomain, byte[] classfileBuffer) {
                java.util.List<String[]> matched = new java.util.ArrayList<>();
                for (String[] t : targets) {
                    if (t[0].equals(className)) matched.add(t);
                }
                if (matched.isEmpty()) return null;
                try {
                    byte[] out = classfileBuffer;
                    for (String[] t : matched) {
                        out = instrument(out, t[1], t[2]);
                    }
                    System.err.println("[agent] 已注入 " + className + "（" + matched.size()
                            + " 个目标，loader=" + (loader == null ? "bootstrap" : loader.getClass().getName()) + "）");
                    return out;
                } catch (Throwable t) {
                    System.err.println("[agent] 注入失败 " + className + ": " + t);
                    return null;
                }
            }
        });
    }

    private static byte[] instrument(byte[] bytes, String method, String argSpec) {
        final boolean wantExit = "exit".equals(argSpec);
        final int argIndex = wantExit ? 0 : Integer.parseInt(argSpec);
        ClassReader cr = new ClassReader(bytes);
        ClassWriter cw = new ClassWriter(cr, 0);
        ClassVisitor cv = new ClassVisitor(Opcodes.ASM9, cw) {
            @Override
            public MethodVisitor visitMethod(int access, String name, String desc,
                                             String signature, String[] exceptions) {
                MethodVisitor mv = super.visitMethod(access, name, desc, signature, exceptions);
                if (!method.equals(name)) return mv;
                final boolean hasThis = (access & Opcodes.ACC_STATIC) == 0;
                final int slot = argIndex + (hasThis ? 1 : 0);
                final char kind = wantExit ? 'L' : argKind(desc, argIndex);
                final char retKind = desc.charAt(desc.indexOf(')') + 1);
                return new MethodVisitor(Opcodes.ASM9, mv) {
                    @Override
                    public void visitCode() {
                        super.visitCode();
                        if (wantExit) return; // 出口模式：入口不打印
                        // System.err.print("[traced] <name> #<idx>= ");
                        super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                "Ljava/io/PrintStream;");
                        super.visitLdcInsn("[traced] " + name + " #" + argIndex + "= ");
                        super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                "print", "(Ljava/lang/String;)V", false);
                        super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                "Ljava/io/PrintStream;");
                        if (kind == 'I' || kind == 'Z' || kind == 'B' || kind == 'C' || kind == 'S') {
                            super.visitVarInsn(Opcodes.ILOAD, slot);
                            super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                    "println", "(I)V", false);
                        } else if (kind == 'J') {
                            super.visitVarInsn(Opcodes.LLOAD, slot);
                            super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                    "println", "(J)V", false);
                        } else {
                            super.visitVarInsn(Opcodes.ALOAD, slot);
                            super.visitMethodInsn(Opcodes.INVOKESTATIC, "java/lang/String",
                                    "valueOf", "(Ljava/lang/Object;)Ljava/lang/String;", false);
                            super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                    "println", "(Ljava/lang/String;)V", false);
                        }
                    }

                    @Override
                    public void visitInsn(int opcode) {
                        if (wantExit && (opcode == Opcodes.ARETURN || opcode == Opcodes.IRETURN)) {
                            // 栈: [v]  →  DUP  →  [v,v]  →  GETSTATIC err  →  [v,v,err]
                            //      →  SWAP  →  [v,err,v]  →  println(...)  →  [v]
                            super.visitInsn(Opcodes.DUP);
                            super.visitFieldInsn(Opcodes.GETSTATIC, "java/lang/System", "err",
                                    "Ljava/io/PrintStream;");
                            super.visitInsn(Opcodes.SWAP);
                            if (opcode == Opcodes.ARETURN) {
                                super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                        "println", "(Ljava/lang/String;)V", false);
                            } else {
                                super.visitMethodInsn(Opcodes.INVOKEVIRTUAL, "java/io/PrintStream",
                                        "println", "(I)V", false);
                            }
                        }
                        super.visitInsn(opcode);
                    }

                    @Override
                    public void visitMaxs(int maxStack, int maxLocals) {
                        super.visitMaxs(maxStack + 6, maxLocals);
                    }
                };
            }
        };
        cr.accept(cv, ClassReader.EXPAND_FRAMES);
        return cw.toByteArray();
    }

    /** 取方法描述符里第 idx 个参数的类型字符（0 基）。 */
    private static char argKind(String desc, int idx) {
        int i = 1;
        int n = 0;
        while (i < desc.length() && desc.charAt(i) != ')') {
            char c = desc.charAt(i);
            int skip = 0;
            if (c == '[') {
                int j = i + 1;
                while (j < desc.length() && desc.charAt(j) == '[') j++;
                if (j < desc.length() && desc.charAt(j) == 'L') {
                    while (j < desc.length() && desc.charAt(j) != ';') j++;
                }
                skip = j - i;
                c = 'L';
            } else if (c == 'L') {
                int j = i;
                while (j < desc.length() && desc.charAt(j) != ';') j++;
                skip = j - i;
            }
            if (n == idx) return c;
            n++;
            i += 1 + skip;
        }
        return 'L';
    }
}
