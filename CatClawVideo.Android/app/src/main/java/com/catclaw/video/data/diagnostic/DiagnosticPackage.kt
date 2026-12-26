package com.catclaw.video.data.diagnostic

import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

/**
 * 诊断包（移植自猫爪音乐 `DiagnosticPackage`）：`debug.log` + `device.txt` 打成一个 zip。
 *
 * <p>只发日志过去时，对方第一个问题一定是「你什么版本、报了几次」，所以设备头必须带上。</p>
 */
class DiagnosticPackage(
    private val logFile: File,
    private val cacheDir: File,
    private val bootFile: File? = null,
    /** 额外附加文件（如 Node 监督进程日志）；条目名取文件名。 */
    private val extraFiles: List<File> = emptyList(),
) {

    /** 返回生成的 zip；日志文件还不存在时也会出一份只含 device.txt 的包。 */
    fun build(
        header: String,
        stamp: String = STAMP.format(Date()),
        crashFile: File? = null,
    ): File {
        cacheDir.mkdirs()
        val target = File(cacheDir, "catclaw_diag_$stamp.zip")
        ZipOutputStream(target.outputStream().buffered()).use { zip ->
            zip.putNextEntry(ZipEntry("device.txt"))
            zip.write(header.toByteArray())
            zip.closeEntry()
            if (logFile.isFile) {
                zip.putNextEntry(ZipEntry("debug.log"))
                zip.write(logFile.readBytes())
                zip.closeEntry()
            }
            if (bootFile != null && bootFile.isFile) {
                zip.putNextEntry(ZipEntry("boot.log"))
                zip.write(bootFile.readBytes())
                zip.closeEntry()
            }
            // 崩溃栈是排查「启动闪退」唯一有效的信息，必须跟诊断包一起发出去
            if (crashFile != null && crashFile.isFile) {
                zip.putNextEntry(ZipEntry("crash.log"))
                zip.write(crashFile.readBytes())
                zip.closeEntry()
            }
            // Node 猫源死在 native 里时 Java 侧没有任何栈，supervisor.log 是唯一能说明
            // 「bundle 加载到哪一步」的线索，必须一起带走（文件本身已在写入端限长）。
            val written = HashSet<String>()
            extraFiles.forEach { extra ->
                if (!extra.isFile || extra.length() <= 0) return@forEach
                val name = extra.name
                if (!written.add(name)) return@forEach
                zip.putNextEntry(ZipEntry(name))
                zip.write(extra.readBytes())
                zip.closeEntry()
            }
        }
        return target
    }

    companion object {
        /** `catclaw_diag_20261130_085203.zip` */
        val STAMP = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US)
    }
}
