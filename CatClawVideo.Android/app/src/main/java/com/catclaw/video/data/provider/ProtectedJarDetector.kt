package com.catclaw.video.data.provider

import android.content.Context
import dalvik.system.DexClassLoader
import java.io.File
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.zip.ZipFile
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * FishGuard / NP 加固包检测与初始化（移植自 TVBox `ProtectedInitJar`）。
 *
 * <p><b>为什么必须有这一层</b>：TVBox 生态里绝大多数商业爬虫包（饭太硬 / 海阔 /
 * Guard 系）不是普通 jar —— 它们是「壳 + 加密 dex + native 解密器」的加固包。
 * 直接 `DexClassLoader` 加载再 `newInstance()` 会失败或在原生层 abort。</p>
 *
 * <p>TVBox 的做法（`JarLoader.load → invokeInit`）：</p>
 * <ol>
 *   <li><b>扫描 dex</b> 判定是不是加固包：找 `com.github.catvod.spider.Init` 是否
 *       同时「含 killProcess 调用」且「白名单里没有本应用包名」。命中即加固。</li>
 *   <li>加固包走 <b>专用初始化</b>：反射 `Init.get()` 拿单例 →
 *       注入 Context → 反射 `DexNative.getLoader(Context)` 拿真实 DexClassLoader →
 *       把 loader 写回 Init 实例的 DexClassLoader 字段 → 再调
 *       `saveConfig()` / `replaceCloudDiskNames()` / `startGoProxy(Context)`。</li>
 *   <li>普通包只需 `Init.init(Context)`。</li>
 * </ol>
 *
 * <p>少了这一步，加固站点的所有接口都会返回 null 或直接崩 —— 这是 107 个
 * csp_ 站点里绝大多数不可用的真正原因。</p>
 */
class ProtectedJarDetector(private val context: Context) {

    /**
     * 前台 Activity 访问器。Guard 系网盘源弹对话框需要 Activity token
     * （jar 内部用 `instanceof Activity` 判断有没有 UI 能力）。
     */
    var currentActivity: (() -> android.app.Activity?)? = null

    /** jar 里是否含 DexNative（= Guard 壳，构造函数会读 Init 单例）。 */
    var lastJarHasGuardNative: Boolean = false
        private set

    /** jar 路径 → 是否加固包（扫描一次后缓存）。 */
    private val cache = ConcurrentHashMap<String, Boolean>()

    fun isProtected(jarPath: String): Boolean =
        cache.getOrPut(jarPath) { scan(jarPath, context.packageName) }

    /**
     * 初始化 jar 的 `Init` 类。
     *
     * @return true = 初始化成功；false = 加固包但绑定失败（调用方应放弃这个 jar）
     */
    fun init(clazz: Class<*>): Boolean {
        val init = try {
            clazz.getMethod("get").invoke(null)
        } catch (t: Throwable) {
            log("[protected] Init.get() 调用失败：${t.javaClass.simpleName}: ${t.message}")
            null
        }
        log("[protected] Init 单例：${if (init == null) "null（后续绑定必然失败）" else init.javaClass.name}")

        bindContext(clazz, init)
        if (!bindDexLoader(clazz, init)) return false

        // 部分 jar 的首页依赖 saveConfig() 初始化的本地配置
        invokeNoArg(clazz, "saveConfig")
        invokeNoArg(clazz, "replaceCloudDiskNames")
        invokeStartGoProxy(clazz)
        dumpInitState(clazz, init)
        return true
    }

    /**
     * jar 里是否有 `com.github.catvod.spider.DexNative`（= Guard 壳的标志类）。
     *
     * <p>dex 特征扫描（找 `Init` + `killProcess` + 白名单）会漏判某些壳，
     * 漏判的后果是走普通 `Init.init()` → 之后 `newInstance()` 时壳内部
     * 把 null 传给 native，**ART 直接 abort**（不可捕获）。所以用「类是否存在」
     * 再做一道兜底判定：只要 jar 带 DexNative，就按加固包流程初始化。</p>
     */
    fun hasDexNative(loader: ClassLoader): Boolean = try {
        loader.loadClass("com.github.catvod.spider.DexNative") != null
    } catch (_: Throwable) {
        false
    }

    /**
     * 把 Context 注入 Init 单例。
     *
     * <p><b>为什么不能直接塞 Context</b>（MAUI 版真机踩过，注释原文照录）：</p>
     * <ul>
     *   <li>Guard 系网盘源要弹「云盘配置」对话框，需要 **Activity** token ——
     *       jar 内部会 `instanceof Activity` 判断有没有 UI 能力，给 Application 会被判成无 UI。</li>
     *   <li>但字段声明类型若是 `android.app.Application`（jun 壳常见），
     *       绑 Activity 会抛 `IllegalArgumentException`。</li>
     * </ul>
     * <p>所以：优先 Activity，遇到声明类型是 Application 的字段才降级绑 Application。
     * 另外必须用「类型可赋值性」判断，不能看字段类型名 —— 混淆后的字段类型名里
     * 根本没有 "Context" 字样（Application 是 Context 子类）。</p>
     */
    private fun bindContext(clazz: Class<*>, init: Any?) {
        if (init == null) return
        val uiContext = currentActivity?.invoke() ?: context

        // ① 优先字段名 "c"
        try {
            clazz.getDeclaredField("c").apply {
                isAccessible = true
                if (java.lang.reflect.Modifier.isStatic(modifiers)) set(null, uiContext) else set(init, uiContext)
            }
            log("[protected] Context → 字段 c")
            return
        } catch (_: Throwable) {
        }

        // ② 按类型可赋值性向上遍历继承链。
        //    ★ 静态字段也必须绑：部分壳把 Context 声明成 `private static Context`，
        //    只绑实例字段会让壳内部的 mContext 恒为 null。而壳的 getSpider 会把
        //    这个 Context 作为第一个参数传给 native DexNative.getSpider(...)，
        //    native 拿 null 去 CallObjectMethod 就是 ART abort
        //    （实测 SeedhubGuard 搜索时闪退：obj == null in call to CallObjectMethod）。
        var type: Class<*>? = clazz
        while (type != null) {
            for (field in type.declaredFields) {
                try {
                    if (!Context::class.java.isAssignableFrom(field.type)) continue
                    // 声明类型是 Application → 只能绑 Application
                    val value: Any = if (field.type == android.app.Application::class.java) {
                        context
                    } else {
                        uiContext
                    }
                    val isStatic = java.lang.reflect.Modifier.isStatic(field.modifiers)
                    field.isAccessible = true
                    if (isStatic) field.set(null, value) else field.set(init, value)
                    log(
                        "[protected] Context → ${type.simpleName}.${field.name}" +
                            "（${if (isStatic) "static " else ""}${field.type.simpleName}）"
                    )
                } catch (t: Throwable) {
                    log("[protected] 绑 Context 到 ${field.name} 失败：${t.javaClass.simpleName}")
                }
            }
            type = type.superclass
        }
    }

    /**
     * 反射 `DexNative.getLoader(Context)` 取真实 DexClassLoader 并绑定到 Init 实例。
     * 这是加固包的核心：加密 dex 由 native 解密后以 DexClassLoader 形式交回来。
     */
    private fun bindDexLoader(clazz: Class<*>, init: Any?): Boolean {
        if (init == null) return false
        var hasGuardNative = false
        try {
            val nativeClass = clazz.classLoader.loadClass("com.github.catvod.spider.DexNative")
            hasGuardNative = true
            lastJarHasGuardNative = true

            val loader = nativeClass.getMethod("getLoader", Any::class.java)
                .invoke(null, context)
            log("[protected] DexNative.getLoader → ${loader?.javaClass?.name ?: "null"}")
            if (loader !is DexClassLoader) {
                // 这一段失败必须留痕：loader 没绑上时，下一个阶段（Guard 构造函数读单例）
                // 会直接 ART abort 且没有任何 Java 异常可捕获（MAUI 版 2026-09-19 真机实测）。
                log("[protected] DexNative.getLoader 返回的不是 DexClassLoader：${loader?.javaClass?.name}")
                return false
            }

            var bound = false
            var type: Class<*>? = clazz
            while (type != null) {
                for (field in type.declaredFields) {
                    if (!DexClassLoader::class.java.isAssignableFrom(field.type)) continue
                    try {
                        val isStatic = java.lang.reflect.Modifier.isStatic(field.modifiers)
                        field.isAccessible = true
                        if (isStatic) field.set(null, loader) else field.set(init, loader)
                        bound = true
                        log(
                            "[protected] loader → ${type.simpleName}.${field.name}" +
                                "（${if (isStatic) "static " else ""}${field.type.simpleName}）"
                        )
                    } catch (t: Throwable) {
                        log("[protected] 绑 loader 到 ${field.name} 失败：${t.javaClass.simpleName}")
                    }
                }
                type = type.superclass
            }
            if (!bound) log("[protected] 找不到可写入 DexClassLoader 的 Init 实例字段")
            return bound
        } catch (_: ClassNotFoundException) {
            // 没有 DexNative = 不是加固包结构，视为正常
            lastJarHasGuardNative = false
            return true
        } catch (t: Throwable) {
            log("[protected] bindDexLoader 失败（hasGuardNative=$hasGuardNative）：${t.javaClass.simpleName}: ${t.message}")
            return false
        }
    }

    private fun invokeNoArg(clazz: Class<*>, name: String) {
        try {
            clazz.getDeclaredMethod(name).apply {
                isAccessible = true
                invoke(null)
            }
        } catch (_: NoSuchMethodException) {
        } catch (t: Throwable) {
            log("[protected] $name 调用失败：${t.message}")
        }
    }

    private fun invokeStartGoProxy(clazz: Class<*>) {
        try {
            clazz.getMethod("startGoProxy", Context::class.java).invoke(null, context)
        } catch (_: Throwable) {
        }
    }

    /**
     * 初始化完成后把 Init 的字段状态打进日志（只看 null / 非 null，不打印内容）。
     *
     * <p>壳内部把某个字段当参数传给 `DexNative.*`，那个字段为 null 就是 abort 的
     * 直接原因。下次排障看这一行即可判断是 Context 没绑上、还是 loader 没绑上。</p>
     */
    private fun dumpInitState(clazz: Class<*>, init: Any?) {
        if (init == null) return
        var type: Class<*>? = clazz
        while (type != null) {
            for (field in type.declaredFields) {
                try {
                    val isStatic = java.lang.reflect.Modifier.isStatic(field.modifiers)
                    field.isAccessible = true
                    val value = field.get(if (isStatic) null else init)
                    log(
                        "[protected] Init 字段 ${type.simpleName}.${field.name}" +
                            "（${if (isStatic) "static " else ""}${field.type.simpleName}）" +
                            " = ${if (value == null) "null" else "非空"}"
                    )
                } catch (_: Throwable) {
                }
            }
            type = type.superclass
        }
    }

    // ── dex 扫描 ────────────────────────────────────────────────

    companion object {
        private const val TAG = "CatClawGuard"

        private val DEX_MAGIC = byteArrayOf('d'.code.toByte(), 'e'.code.toByte(), 'x'.code.toByte())

        var logger: ((String) -> Unit)? = null

        /** 同时进 logcat，避免生产路径没有出口时排障只能靠猜。 */
        private fun log(msg: String) {
            android.util.Log.i(TAG, msg)
            logger?.invoke(msg)
        }

        /** 扫 jar 内所有 dex，任一命中加固特征即判定为加固包。 */
        private fun scan(jarPath: String, packageName: String): Boolean {
            return try {
                val file = File(jarPath)
                if (!file.exists()) return false
                if (isDexFile(file)) {
                    return checkDex(file.readBytes(), packageName)
                }
                ZipFile(file).use { zip ->
                    val entries = zip.entries()
                    while (entries.hasMoreElements()) {
                        val e = entries.nextElement()
                        if (!e.name.endsWith(".dex")) continue
                        val bytes = zip.getInputStream(e).use { it.readBytes() }
                        if (checkDex(bytes, packageName)) return true
                    }
                }
                false
            } catch (t: Throwable) {
                log("[protected] 扫描失败：${t.message}")
                false
            }
        }

        private fun checkDex(data: ByteArray, packageName: String): Boolean {
            if (data.size < 112) return false
            if (!data.startsWith(DEX_MAGIC)) return false
            return try {
                DexScan(data, packageName).isProtected()
            } catch (_: Throwable) {
                false
            }
        }

        private fun isDexFile(file: File): Boolean = try {
            RandomAccessFile(file, "r").use { raf ->
                val magic = ByteArray(3)
                raf.readFully(magic)
                magic.contentEquals(DEX_MAGIC)
            }
        } catch (_: Throwable) {
            false
        }

        private fun ByteArray.startsWith(prefix: ByteArray): Boolean {
            if (size < prefix.size) return false
            for (i in prefix.indices) if (this[i] != prefix[i]) return false
            return true
        }
    }

    /**
     * dex 结构解析器：只做「是不是加固包」这一个判断。
     *
     * <p>判定条件（对齐 TVBox）：dex 里存在 `Lcom/github/catvod/spider/Init;`，
     * 且该类方法里调用了 `android.os.Process.killProcess`（反调试），
     * 且其 `init` 方法引用的字符串白名单中**不含本应用包名**。</p>
     */
    private class DexScan(private val data: ByteArray, packageName: String) {

        private val stringIdsSize = uint(0x38)
        private val stringIdsOff = uint(0x3c)
        private val typeIdsSize = uint(0x40)
        private val typeIdsOff = uint(0x44)
        private val methodIdsSize = uint(0x58)
        private val methodIdsOff = uint(0x5c)
        private val classDefsSize = uint(0x60)
        private val classDefsOff = uint(0x64)
        private val whitelist = Whitelist(packageName)

        fun isProtected(): Boolean {
            var hasInit = false
            var hasKillProcess = false
            var checkedWhitelist = false
            for (i in 0 until classDefsSize) {
                val off = classDefsOff + i * 32
                val desc = typeDesc(uint(off))
                if (!desc.startsWith("Lcom/github/catvod/spider/Init")) continue
                hasInit = hasInit || desc == "Lcom/github/catvod/spider/Init;"
                val classDataOff = uint(off + 24)
                if (classDataOff <= 0) continue
                if (desc == "Lcom/github/catvod/spider/Init;") {
                    checkedWhitelist = true
                    if (scanInitWhitelist(classDataOff)) return false
                }
                hasKillProcess = hasKillProcess || scanKillProcess(classDataOff)
                if (hasInit && hasKillProcess && checkedWhitelist) return true
            }
            return hasInit && hasKillProcess
        }

        private fun scanInitWhitelist(off: Int): Boolean {
            val cursor = intArrayOf(off)
            val staticFields = uleb(cursor)
            val instanceFields = uleb(cursor)
            val directMethods = uleb(cursor)
            val virtualMethods = uleb(cursor)
            skipFields(cursor, staticFields + instanceFields)
            return scanInitMethods(cursor, directMethods) || scanInitMethods(cursor, virtualMethods)
        }

        private fun scanInitMethods(cursor: IntArray, count: Int): Boolean {
            var methodIdx = 0
            for (i in 0 until count) {
                methodIdx += uleb(cursor)
                uleb(cursor)
                val codeOff = uleb(cursor)
                if (codeOff <= 0 || methodIdx >= methodIdsSize) continue
                if (methodName(methodIdx) == "init" && scanWhitelist(codeOff)) return true
            }
            return false
        }

        private fun scanKillProcess(off: Int): Boolean {
            val cursor = intArrayOf(off)
            val staticFields = uleb(cursor)
            val instanceFields = uleb(cursor)
            val directMethods = uleb(cursor)
            val virtualMethods = uleb(cursor)
            skipFields(cursor, staticFields + instanceFields)
            return scanKillMethods(cursor, directMethods) || scanKillMethods(cursor, virtualMethods)
        }

        private fun scanKillMethods(cursor: IntArray, count: Int): Boolean {
            var methodIdx = 0
            for (i in 0 until count) {
                methodIdx += uleb(cursor)
                uleb(cursor)
                val codeOff = uleb(cursor)
                if (codeOff > 0 && scanKillProcessCode(codeOff)) return true
            }
            return false
        }

        /** 扫 init 方法字节码里的 const-string（0x1a 是 8 位 string 索引，0x1b 是 16 位）。 */
        private fun scanWhitelist(codeOff: Int): Boolean {
            val insnsSize = uint(codeOff + 12)
            val insnsOff = codeOff + 16
            val end = insnsOff + insnsSize * 2
            var off = insnsOff
            while (off + 1 < end && off + 1 < data.size) {
                val op = data[off].toInt() and 0xff
                if (op == 0x1a && off + 3 < end) {
                    if (whitelist.contains(string(ushort(off + 2)))) return true
                } else if (op == 0x1b && off + 5 < end) {
                    if (whitelist.contains(string(uint(off + 2)))) return true
                }
                off += 2
            }
            return false
        }

        /** 扫是否调用 android.os.Process.killProcess（invoke-static 家族 0x6e–0x72）。 */
        private fun scanKillProcessCode(codeOff: Int): Boolean {
            val insnsSize = uint(codeOff + 12)
            val insnsOff = codeOff + 16
            val end = insnsOff + insnsSize * 2
            var off = insnsOff
            while (off + 3 < end && off + 3 < data.size) {
                val op = data[off].toInt() and 0xff
                if (op in 0x6e..0x72 && isKillProcess(ushort(off + 2))) return true
                off += 2
            }
            return false
        }

        private fun skipFields(cursor: IntArray, count: Int) {
            for (i in 0 until count) {
                uleb(cursor)
                uleb(cursor)
            }
        }

        private fun isKillProcess(methodIdx: Int): Boolean {
            if (methodIdx < 0 || methodIdx >= methodIdsSize) return false
            return methodClass(methodIdx) == "Landroid/os/Process;" && methodName(methodIdx) == "killProcess"
        }

        private fun methodClass(methodIdx: Int) = typeDesc(ushort(methodIdsOff + methodIdx * 8))
        private fun methodName(methodIdx: Int) = string(uint(methodIdsOff + methodIdx * 8 + 4))

        private fun typeDesc(typeIdx: Int): String {
            if (typeIdx < 0 || typeIdx >= typeIdsSize) return ""
            return string(uint(typeIdsOff + typeIdx * 4))
        }

        private fun string(stringIdx: Int): String {
            if (stringIdx < 0 || stringIdx >= stringIdsSize) return ""
            val cursor = intArrayOf(uint(stringIdsOff + stringIdx * 4))
            uleb(cursor)
            val start = cursor[0]
            var end = start
            while (end < data.size && data[end] != 0.toByte()) end++
            return try {
                String(data, start, end - start, Charsets.UTF_8)
            } catch (_: Throwable) {
                ""
            }
        }

        private fun uleb(cursor: IntArray): Int {
            var result = 0
            var shift = 0
            while (cursor[0] < data.size) {
                val b = data[cursor[0]++].toInt() and 0xff
                result = result or ((b and 0x7f) shl shift)
                if ((b and 0x80) == 0) break
                shift += 7
            }
            return result
        }

        private fun ushort(off: Int): Int {
            if (off < 0 || off + 1 >= data.size) return 0
            return (data[off].toInt() and 0xff) or ((data[off + 1].toInt() and 0xff) shl 8)
        }

        private fun uint(off: Int): Int {
            if (off < 0 || off + 3 >= data.size) return 0
            return (data[off].toInt() and 0xff) or
                ((data[off + 1].toInt() and 0xff) shl 8) or
                ((data[off + 2].toInt() and 0xff) shl 16) or
                ((data[off + 3].toInt() and 0xff) shl 24)
        }
    }

    /**
     * 包名白名单。
     *
     * <p>加固包会在 `Init.init` 里检查「调用方包名是否在授权列表」，
     * 这是商业包防止被第三方壳直接复用的手段。TVBox 的处理是：把白名单编译期
     * 写死的那串包名（可能是 AES 加密的）解出来，如果里面有自己就直接跳过加固判定
     * —— 因为那说明这个包本来就允许 TVBox 用。</p>
     */
    private class Whitelist(private val packageName: String) {

        fun contains(value: String): Boolean {
            if (packageName.isEmpty() || value.isEmpty()) return false
            if (packageName == value || containsItem(value)) return true
            return containsItem(decrypt(value))
        }

        private fun containsItem(text: String): Boolean {
            if (text.isEmpty()) return false
            var start = 0
            while (start <= text.length) {
                var end = text.indexOf(',', start)
                if (end < 0) end = text.length
                if (packageName == text.substring(start, end).trim()) return true
                start = end + 1
            }
            return false
        }

        private fun decrypt(value: String): String {
            if (!isCipherText(value)) return ""
            return try {
                val key = AES_KEY.toByteArray(Charsets.UTF_8)
                val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
                cipher.init(
                    Cipher.DECRYPT_MODE,
                    SecretKeySpec(key, "AES"),
                    IvParameterSpec(key),
                )
                String(cipher.doFinal(android.util.Base64.decode(value, android.util.Base64.DEFAULT)), Charsets.UTF_8)
            } catch (_: Throwable) {
                ""
            }
        }

        private fun isCipherText(value: String): Boolean {
            val len = value.length
            if (len < 24 || len % 4 != 0) return false
            var padding = 0
            for (i in 0 until len) {
                val c = value[i]
                when {
                    c == '=' -> {
                        padding++
                        if (i < len - 2) return false
                    }
                    !isBase64(c) -> return false
                }
            }
            val rawLen = len * 3 / 4 - padding
            return rawLen > 0 && rawLen % 16 == 0
        }

        private fun isBase64(c: Char): Boolean =
            (c in 'A'..'Z') || (c in 'a'..'z') || (c in '0'..'9') || c == '+' || c == '/'

        companion object {
            /** 与 TVBox 一致的固定密钥（白名单本身就是用它的 AES-CBC 加密的）。 */
            private const val AES_KEY = "1234123412341234"
        }
    }
}
