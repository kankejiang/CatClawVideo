# armlayer —— B+C 方案的 ARM 执行层（原型）

> 目标：把「跑 FishGuard 壳的 ARM 机器码」这件事，从 **Android 模拟器（2.7GB 下载 + 8.9GB scratch + 3~4GB 内存）**
> 压缩成 **17.4MB + 200ms** 的用户态方案。

## 一、为什么必须要 ARM 执行层（实测结论）

订阅里的 104 个站全部共用同一个 jar，jar 里是 FishGuard 壳：

| 证据 | 实测结果 |
| --- | --- |
| jar 结构 | `classes.dex`（壳）+ `assets/FishGuard-v7.so`(ARM32) + `FishGuard-v8.so`(**AArch64**) + `FishGuard.md5` |
| dex 反汇编 | 每个爬虫方法体只有一条 `FishCrypto.beginHostEntry(...)` 跳转 |
| `FishNative` | 48 个 native 方法：`_secAesCbcDec/Enc`、`_pan123UnlimitedUrl`、`hostInit/hostApply/hostAllowed`、`guardLease/guardUse` 全在 so 里 |
| 桌面 JRE 直跑（方案 B） | 12 个 android 桩补齐后类能 load，但 `homeContent` 永远 `{"hostAdmission":"pending"}` |

⇒ **纯 Java 走不通**；ARM 机器码必须真的被执行。

## 二、C 方案验证结果（2026-11-08 实测通过）

```
qemu-aarch64-static 7.2.22  +  真实 AArch64 bionic（从 arm64 真机 adb pull）
        ↓
jnihost_arm64（我们自己写的 13KB JNI 宿主）
        ↓ dlopen
FishGuard-v8.so → Java_..._FishNative_register(env, clazz)
        ↓ RegisterNatives 抓到 44 个真实函数地址
CALL spVer        → 20261027                    ← 真实版本号
CALL defCfg       → {"ver":20261027,"notice":…} ← 真实产品配置（含 playTag/goUrl/iconBase）
CALL hostAllowed  → 0（hostInit 未调用，符合预期）
```

**这是硬证据：ARM 代码在 x86 Windows 上真的跑起来了，而且吐出了真实业务数据。**

## 三、体积与速度

| 组成 | 大小 |
| --- | --- |
| `qemu-aarch64-static` | 12.3 MB |
| bionic sysroot（linker64 + libc/libdl/libm/liblog/libc++） | 4.3 MB |
| `jnihost_arm64` | 77 KB |
| `FishGuard-v8.so` | 0.7 MB |
| **合计** | **17.4 MB** |
| 对比：Android 模拟器 | 2696 MB 下载 + 8919 MB scratch |

启动耗时：**冷启 2.7s（含 WSL VM 启动）/ 热启 207ms**。

## 四、前提：需要 WSL2

`qemu-aarch64-static` 是 Linux ELF（QEMU 用户态模拟不支持原生 Windows）。
所以 B+C 的落地形态是：

```
Windows .NET 播放器（B：桌面 JRE 跑 jar 的 Java 部分）
      │  本地 socket / stdio
      ▼
WSL2（Debian，已装在你机器上）→ qemu-aarch64-static → jnihost → FishGuard-v8.so（C）
```

WSL2 本身是个轻量 VM（~300-500MB 常驻），但比 Android 模拟器轻 5~8 倍，
且不需要 2.7GB 的 AVD 镜像。

## 五、文件

| 文件 | 作用 |
| --- | --- |
| `src/jnihost.c` | ARM 侧 JNI 宿主：造 JNIEnv、调 register、按签名派发 44 个 native 方法 |
| `src/jni_indices.h` | 从 NDK `jni.h` 解析出的 233 个 JNI 槽位索引（自动生成） |
| `src/jni_stubs.h` | 233 个日志桩，用来定位壳调了哪个未实现函数（自动生成） |
| `src/selftest.c` | 最小 ARM64 自检（dlopen/dlsym） |
| `scripts/build.sh` | 交叉编译 + 拉 bionic + 自检 |

## 六、关键坑（都已踩过）

1. **JNIEnv 布局**：C++ 编译的 so 里 `JNIEnv` 是 `_JNIEnv*`，**首字段才是函数表指针**。
   直接传 `&struct JNINativeInterface` 会让它把函数表当 NULL 解引用 —— 实测 `fault addr 0x30`（= `6*8`，正好是 `FindClass` 的槽位）。
2. **stdio 会被关**：壳有反调试，会把 stdout/stderr 重定向掉。诊断日志必须写独立文件，且在 `dlopen` 之前就 `fopen`。
3. **/tmp 不存在**：bionic 环境里没有 `/tmp`（Android 没有），日志路径要显式给。
4. **NDK 自带的 libc.so 是 stub**（199KB，只够链接）；运行必须用**设备上拉的真实 libc.so**（1365KB）。

## 七、准入链推进情况（2026-11-08 21:30）

\`\`\`
CALL hostInit(Context 占位)   → V ok        （不崩，说明 Context 桩够用）
CALL hostApply(defCfg 输出)   → I -1        （拒绝：defCfg 是"服务端默认配置"，不是用户配置）
CALL hostAllowed()            → Z 0         （准入未过，符合 -1 的结果）
CALL hostStatus()             → 空串
\`\`\`

结论：**架构可行，剩下的是准入协议问题**（要用 hostApply 期望的那份配置，
来自服务端握手后下发的用户配置，不是 defCfg 的默认值）。这不是"跑不跑得起来"的问题。
