package bridge;

import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;

import java.util.HashSet;
import java.util.Set;

/**
 * Gate Patcher —— 把壳里指定的布尔判定方法**直接改成 return true**。
 *
 * <p>为什么要这个：FishGuard 壳的就绪判定（实测 merge.A.N1 的 E()/y()/z(J)）读的是它自己
 * 虚拟机里的内部值，六轮实验证明这些值不来自 prefs / 网络 / hostStatus / hostAllowed /
 * _guardReady / guardLease / Context。与其继续猜"它读什么"，不如直接把这几个判定的结果钉住，
 * 看壳是否就能继续往下走 —— 这既是验证，也是最后手段。</p>
 *
 * <p>开关：<code>-Dcatclaw.gates=&lt;类名#方法名&gt;[,更多]</code>，类名支持简单名或全名，例如：</p>
 * <pre>
 *   -Dcatclaw.gates=merge.A.N1#E,merge.A.N1#y,merge.A.N1#z
 * </pre>
 */
public final class GatePatcher {

    private GatePatcher() { }

    private static final Set<String> TARGETS = new HashSet<>();

    /** 用「类#!方法」形式指定"钉成 false"的目标（默认是 true）。 */
    private static final Set<String> FALSE_TARGETS = new HashSet<>();

    private static boolean wantFalse(String className, String method) {
        for (String t : FALSE_TARGETS) {
            int i = t.indexOf('#');
            if (i < 0) continue;
            String cls = t.substring(0, i), m = t.substring(i + 1);
            if ((className.equals(cls) || className.endsWith("." + cls)) && method.equals(m)) return true;
        }
        return false;
    }

    static {
        String spec = System.getProperty("catclaw.gates", "");
        for (String part : spec.split(",")) {
            String s = part.trim();
            if (s.isEmpty()) continue;
            if (s.contains("#!")) {
                FALSE_TARGETS.add(s.replace("#!", "#"));
                TARGETS.add(s.replace("#!", "#"));
            } else {
                TARGETS.add(s);
            }
        }
    }

    public static boolean enabled() { return !TARGETS.isEmpty(); }

    /** 该类名（点分全名）是否有要改的方法。 */
    public static boolean wants(String className) {
        for (String t : TARGETS) {
            int i = t.indexOf('#');
            String cls = i < 0 ? t : t.substring(0, i);
            if (className.equals(cls) || className.endsWith("." + cls)) return true;
        }
        return false;
    }

    private static boolean hit(String className, String method) {
        for (String t : TARGETS) {
            int i = t.indexOf('#');
            if (i < 0) continue;
            String cls = t.substring(0, i), m = t.substring(i + 1);
            if ((className.equals(cls) || className.endsWith("." + cls))
                    && ("*".equals(m) || method.equals(m))) return true;
        }
        return false;
    }

    /** 通配模式只钉"无参返回 boolean"的方法，避免误伤其它逻辑。 */
    private static boolean hitStrict(String className, String method, String desc) {
        for (String t : TARGETS) {
            int i = t.indexOf('#');
            if (i < 0) continue;
            String cls = t.substring(0, i), m = t.substring(i + 1);
            if (!(className.equals(cls) || className.endsWith("." + cls))) continue;
            if ("*".equals(m)) {
                if (desc.endsWith(")Z") && desc.indexOf(')') == 1) return true;  // 无参 boolean
            } else if (method.equals(m)) return true;
        }
        return false;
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
                    String dotted = cls[0] == null ? "" : cls[0].replace('/', '.');
                    if (!hitStrict(dotted, name, desc)) return super.visitMethod(access, name, desc, sig, ex);
                    System.err.println("[gates] 钉住判定 " + dotted + "." + name + desc + " → 常量返回");
                    MethodVisitor mv = super.visitMethod(access, name, desc, sig, ex);
                    return new MethodVisitor(Opcodes.ASM9, mv) {
                        @Override public void visitCode() {
                            // 不放行原字节码：直接给常量返回（Z→1、I→1、J→1、对象→this/null）
                            super.visitCode();
                            char r = desc.charAt(desc.indexOf(')') + 1);
                            switch (r) {
                                case 'Z': case 'I': case 'S': case 'B': case 'C':
                                    super.visitInsn(wantFalse(dotted, name) ? Opcodes.ICONST_0 : Opcodes.ICONST_1);
                                    super.visitInsn(Opcodes.IRETURN);
                                    break;
                                case 'J':
                                    super.visitInsn(Opcodes.LCONST_1);
                                    super.visitInsn(Opcodes.LRETURN);
                                    break;
                                case 'V':
                                    super.visitInsn(Opcodes.RETURN);
                                    break;
                                default:
                                    super.visitInsn(Opcodes.ACONST_NULL);
                                    super.visitInsn(Opcodes.ARETURN);
                                    break;
                            }
                        }
                        @Override public void visitMaxs(int ms, int ml) { super.visitMaxs(Math.max(ms, 4), ml); }
                        @Override public void visitEnd() { super.visitEnd(); }
                    };
                }
            }, 0);
            return cw.toByteArray();
        } catch (Throwable t) {
            System.err.println("[gates] 改造失败，按原类加载: " + t);
            return bytes;
        }
    }
}
