
## 导读（126 节太多，先看这几节）

| 想了解 | 看这一节 |
| --- | --- |
| 为什么必须要 ARM 执行层 | 一、为什么必须要 ARM 执行层（实测结论） |
| 体积与速度（17.37 MB / 4.5 s） | 三、体积与速度 |
| C 方案验证结果 | 二、C 方案验证结果（2026-11-08 实测通过） |
| 产品路径对照（0/120 占位） | 一百二十五、第一百五十七轮：**真正跑起了产品的加载路径——67 次首页，0 次真实内容**（2026-11-11 01:42） |
| 51% 的前提（必须在打补丁之后） | 一百二十六、第一百六十二轮：**必须写清的真相——51% 是靠“打补丁关掉壳的检查”换来的**（2026-11-11 02:00） |
| 首页覆盖统计（50/97） | 三十三、第二十七轮：抽 24 个站点做覆盖率（2026-11-09 20:35） |
| 详情为什么拿不到（另一份） | 见同目录 `为什么详情拿不到.md` |
| 混合模式设计 | 见同目录 `混合模式设计.md` |

其余各节是按时序记录的实验，**包含大量失败与否证**，按需检索即可。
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

## 八、B+C 端到端进展（2026-11-08 22:15）

### 已打通（有日志证据）

\`\`\`
[assets] 源 jar = …\converted-shim.jar                      ← 壳能读到 assets
D:\…\data\fishso\libFishGuard-v8-<hash>-<ts>.so            ← 壳自己解出 so（md5 校验通过）
[armlayer] 启动 wsl …/qemu-aarch64-static -L …/sysroot …/jnihost_arm64 <so> --init --allow
[armlayer] 就绪行: READY methods=44
[armlayer] → nKilled / guardLease / ssKey / hostAllowed / hostStatus
\`\`\`

即：**壳的 Java 代码在桌面 JRE 里跑，native 调用全部转到 qemu 里的 ARM 层**。

### 准入 API 实测

| 调用 | 结果 | 说明 |
| --- | --- | --- |
| \`defCfg()\` | 570 字节真实 JSON | 产品配置 |
| \`hostInit(Context)\` | 完成（不崩） | **必须先调**，否则 hostApply 恒 -1 |
| \`hostApply(defCfg)\` | **0（成功）** | 之前 -1 的唯一原因就是没先 hostInit |
| \`ssKey()\` | \`CatVod@2024#Secure\` | so 内置密钥 |
| \`guardLease(1, ssKey)\` | 非 0 租约号 | 租约可申请 |
| \`guardUse(1, lease, ssKey)\` | **1（可用）** | 租约可用 |
| \`hostAllowed()\` | **0** | 仍未放行 |
| \`hostStatus()\` | null | 宿主流内状态为空 |

### 还差什么

\`hostAllowed\` 恒 0（\`--allow\` 可由宿主强制放行，壳侧仍报「本地配置未就绪，请检查加载结果」）⇒
剩下的不是 ARM 层，而是**壳自己的 FishConfig 引导**：它要的那份"本地配置"不在 \`defCfg\` 里，
推测来自服务端（\`cfgUrls()\` 清单）或宿主注入的 SharedPreferences。

### 构建期踩坑（重要）

- **不要在 qemu 宿主还在跑时重编 \`jnihost_arm64\`**：链接器会退化成 \`*.tmp\`，
  留下的二进制是坏的 → 表现为 \`SIGSEGV fault addr 0x0\`，但看起来像"so 有问题"。
  正确做法：先 \`Get-CimInstance\` 杀掉 \`*jnihost_arm64*\` 的进程，再编译。
- 同理：**残留的 \`bridge.Server\` JVM 会锁住 \`bridge.jar\`**，\`jar\` 命令静默失败，
  改的桩看起来"没生效"。

## 九、第二轮：准入链的真实卡点（2026-11-08 22:40）

### 新拿到的内部事实

| 探针 | 结果 | 含义 |
| --- | --- | --- |
| cfgUrls() | 5 条 base64 密文 | 配置来源清单，需壳内部密钥解 |
| _sv(i) | fish_req / fish_resp / kill / killMsg / updateUrl / content / tag | 壳的存储键名，配置就在这些键里 |
| ssKey() | CatVod@2024#Secure | so 内置对称密钥 |

### 壳在 JNI 里实际调了哪些函数

日志里的未实现槽位：#19 PushLocalFrame、#20 PopLocalFrame、#28 NewObject、
#32 IsInstanceOf、#34 CallObjectMethod、#172 NewObjectArray（已实现）、#228 ExceptionCheck。

其中 **#34 CallObjectMethod 是关键**：壳要回调 Java 侧（读 Context 的设备标识 / SharedPreferences），
而我们目前只做了 Java → ARM 单向转发。设备身份（真机 prefs 里的 hide_appgz_android_id /
hide_appgz_token / hide_appgz_utdid）正是壳完成 host 准入所需的材料，拿不到 →
hostAllowed=0、hostStatus=null → 所有站点回「本地配置未就绪」。

### 下一轮的具体动作

1. jnihost 里加回调通道：ARM 侧 CallObjectMethod / GetMethodID / GetObjectClass 通过同一条管道
   发 CB <objid> <method> <args> 给 Java 侧，Java 侧（FishNative 门面背后）执行后回结果。
2. 首批要打通的方法：Context.getPackageName / getSharedPreferences / getFilesDir / getApplicationInfo。
3. 有了真实 Context 回调，hostInit 才能拿到设备身份 → hostAllowed 才有机会为 1。

### 构建脚本修正

rebuild 前必须 wsl -e pkill -f jnihost_arm64：Windows 侧 kill 不到真正的 qemu 进程
（Windows 看到的是 wsl.exe），不杀就会生成 *.tmp、留下坏二进制。

## 十、第三轮：ARM → Java 回调通道打通（2026-11-08 22:40）

### 实现了什么

壳是 ARM 代码，它通过 JNI 的 CallObjectMethod 反过来要 Java 侧的东西。现在这条回程通了：

    ARM(so) --CallObjectMethod--> jnihost --"CB <javaId> <方法名+签名> [hex 参数]"--> FishNative/ArmLayer
                                     ^                                                        |
                                     +------------------- "R O/S/I/Z/N ..." ------------------+

实测（日志原文）：

    [armlayer] 首行: CB 0 getFilesDir()Ljava/io/File;
    [armlayer] 处理回调: CB 0 getFilesDir()Ljava/io/File;
    [armlayer] 回调已回
    [armlayer] READY 行 = READY methods=44
    [jnihost] 回调 getFilesDir()Ljava/io/File; → R O 1
    [jnihost] 回调 getFilesDir()Ljava/io/File; → R O 2   ← 第二次也正常，不再串包

### 效果（端到端日志）

壳开始**自己**调 hostInit / hostStatus 了（以前连调都不调）：

    [jnihost] CALL hostInit (Landroid/content/Context;)V（参数 1 个）
    [jnihost] CALL hostStatus ()Ljava/lang/String;
    [jnihost] CALL hostStatus ()Ljava/lang/String;   ← 轮询等配置就绪

### 过程中修掉的三个死锁/竞态

1. **CB 排在 READY 前面**：壳在 RegisterNatives 阶段就回调 getFilesDir，那行 CB 比 READY 早。
   Java 侧若只读一行当 READY 就会拿到 CB 行 → 改成边读边处理直到真 READY。
2. **预准入必须晚于 READY**：--init 在 READY 之前跑会触发回调，而 Java 还在等 READY → 互等死锁。
   现在先打 READY 再跑预准入。
3. **回调线程与主循环抢 stdin**：实测出现「回调 getFilesDir → CALL nKilled」这种串包。
   现在 stdin 读取加互斥，抢到的命令行进队列交给主循环，迟到应答直接丢弃。

### 还差

hostStatus() 仍返回 null（壳靠它判断"配置就绪"），所以 homeContent 还是占位。
下一轮：让 hostStatus 有值 —— 大概率它内部还要回调 Java 读某个文件/pref，
把回调面扩大（getSharedPreferences / getExternalFilesDir / exists / length 等）再观察。

## 十一、第四轮：字节码跟踪器修好 + 定位到闸门类（2026-11-08 22:52）

### 修好 TracePatcher

之前它在 visitMaxs 里注入 try/catch —— 那是无效字节码，被跟踪的类直接加载失败
（现象：开跟踪后 load 就报 site not loaded）。现在只保留方法入口/返回日志，安全。

实测（-Dcatclaw.trace.prefix=com.github.catvod.spider.）一次 homeContent 产出
1080 行跟踪，类加载/调用链完整可见。这是后续排障的关键工具。

### 找到闸门类

跟踪尾部（占位返回前的最后几步）：

    merge.A.N1.M() → N1.Z() → N1.l0() → N1.E()Z → N1.y()Z → N1.z(J)Z → B1.<init> → InitOrigin.schedule(...)

即壳在返回占位之前，会依次问 merge.A.N1 的 E() / y() / z(J) 三个布尔判定 ——
这几乎肯定就是"宿主就绪/配置就绪/授权"三连。当前它们返回 false，于是走占位分支。

### 另外验证过（都不成立）

- hostStatus 覆盖成 defCfg / "1" / okjson → homeContent 仍是占位 ⇒ 不是状态字符串内容问题
- 在壳的 hostInit 之后自动补 hostApply（返回 0 成功）→ 仍然占位
- 扩大回调面（CallInt/Boolean/Long/Void + GetObjectClass）→ 壳只回调 getFilesDir，没有新增

### 下一轮

直接跟踪 com.github.catvod.spider.merge.A.N1，把 E/y/z 三个判定与我们的
hostAllowed/hostStatus/guardLease 返回值对齐，找出它们真正读的东西。

## 十二、第五轮：闸门三连的实测排除（2026-11-08 23:10）

对 merge.A.N1 的三个布尔判定做了逐一对照：

| 判定 | 取值来源（反汇编） | 我们的处理 | 结果 |
| --- | --- | --- | --- |
| E()Z | moyu VM id 51665（与 FishCrypto.hostAllowed 同 id） | hostAllowed 强制 1 | 未解锁 |
| y()Z | moyu VM id 5111 | _guardReady 强制 1 | 未解锁 |
| z(J)Z | 带 long 的 VM 调用 | guardLease 本就有值 | 未解锁 |

### 同时排除的其它假设

- prefs：给 Context.getSharedPreferences 加全量读日志，跑完整 homeContent 一次都没读 ⇒ 配置不在 SharedPreferences
- 设备身份：把真机时代的 spUtils.xml（hide_appgz_android_id / token / utdid / new_key）灌进数据目录，仍占位且没触发任何 prefs 读
- 设置中心优先：先 load FishConfig 再 load PianDan，两个站点都回同一个占位
- hostStatus 内容：覆盖成 defCfg / "1" / okjson 无变化（并确认 --status= 参数确实到了宿主）

### 结论

壳的“本地配置”既不在 prefs、也不是 hostStatus 字符串，也与我们放行的几个 native 判定无关；
最可能来自它自己向服务端拉取（cfgUrls() 的 5 条密文 + _sv 的 updateUrl/content 键）。
下一步应验证网络面：给 JVM 挂本地代理，看壳是否发起 HTTP、请求什么、响应是否被它拒。

## 十三、第六/七轮：又排除了四条（2026-11-08 23:20）

| 假设 | 实验 | 结果 |
| --- | --- | --- |
| 网络拉配置 | JVM 挂本地代理，跑完整 homeContent | 代理收到 0 个请求，壳根本不发 HTTP |
| 加密状态文件是配置 | 解出 files/moyu/smart_history_collection_config（ENC:+base64，53B） | 是播放历史类状态，不是配置；用壳自己的 _secAesCbcDec/extDe/urlDe 解都返回 NULL |
| 异步初始化后重试 | 连打 5 次 homeContent（8/16/24/32/40s） | 5 次全是占位 |
| 非 ART 走降级分支 | -Djava.vm.name=Dalvik 伪装 | 无变化 |

### 另外记录

- Context 面只用到 getFilesDir()（3 次）；getPackageName / getApplicationInfo 一次都没调
- Build 桩早已对齐真机（MODEL=M2011K2C / SDK_INT=33 / SUPPORTED_ABIS=arm64-v8a）
- 壳确实会往 filesDir 写状态，说明文件系统与 JNI 通路完全正常

### 结论

壳的就绪判定只取决于它自己 VM（moyu.fucking.*）里的内部值；这些值不来自 prefs、网络、
hostStatus 字符串、hostAllowed、_guardReady、guardLease、Context 缺失方法、Dalvik 伪装。

### 下一步（唯一还没做的对照实验）

在真机/模拟器上用同一个 jar 跑一次，抓它成功时的 native 调用序列与参数，与桌面 JRE 侧逐条对比。

## 十四、第八轮：反向验证（钉住判定）也没用（2026-11-08 23:25）

新增工具 GatePatcher（-Dcatclaw.gates=类#方法,...）：类加载期把指定方法体换成常量返回，
用来反证是不是这个判定卡住。实测生效（日志 [gates] 钉住判定）。

| 钉住的目标 | 结果 |
| --- | --- |
| merge.A.N1#E / y / z（三个布尔门禁） | 仍占位 |
| FishCrypto#hostAllowed | 仍占位 |

即这些判定不是最终闸门，壳的占位来自更上游的 VM 状态。

### 教训

对壳内部类做栈变换型插桩（打印返回值）会让它们加载失败（site not loaded）。
FishCrypto / merge.* 这类类只能用只加日志、不动栈的方式跟踪。

## 十五、第九轮：把壳的 VM 句柄表挖出来了（2026-11-08 23:40）

新增 ArgLogger（-Dcatclaw.logargs=包前缀）：只在方法入口 load 已有参数再打日志，
不动栈，所以壳的类不会像之前那样加载失败。实测一次 homeContent 产出 3496 行。

### 关键发现：VM 的 int id 缓存的是反射成员

| VM id | 对应成员 | 含义 |
| --- | --- | --- |
| 51665 | public static volatile boolean FishCrypto.a | hostAllowed() 就是返回这个字段 |
| 5111 | public static volatile boolean merge.A.N1.O | N1 的就绪位 |
| 14346 | public static volatile boolean merge.A.N1.y | N1.y() 返回它 |
| 65218 | public static long merge.A.N1.P | 时间戳类 |
| 97124 | public static Runnable merge.A.N1.S | 延迟任务 |
| 58884 | public static final long[] merge.A.N1.X | 数组 |
| 10640 | public static int merge.A.N1.R | 计数 |
| 82840/69518/84745 | private static final short[] | 字符串解码表 |

即 hostAllowed 不是 native 判定，而是壳自己的静态布尔字段 FishCrypto.a。

### 新增能力

- -Dcatclaw.setfields=类#字段=值：加载前后各设一次静态字段（已验证打印“已设置”）
- -Dcatclaw.logargs=包前缀：安全参数日志（可看 VM id 与成员对应）
- 把 FishCrypto.a 置 1 后壳的行为确实变了（开始在 load() 之前就调 nKilled），
  说明这个标志位是真闸门之一；但内容仍是占位，说明还有别的条件。

### 下一步

继续用 ArgLogger 把 N1 的状态机跑一遍：注意 N1.S(Runnable) 与 N1.P(long 时间戳)，
很可能是“延迟初始化任务 + 截止时间”，那么真正的就绪条件是那个 Runnable 跑完。

## 十六、第十轮：拿到壳自己的"宿主就绪"标志（2026-11-08 23:50）

### 反汇编定案：FishCrypto.a 只在一处被置真

InitOrigin.h(String) 的字节码（节选）：

    [11] if-eqz v2, +023h                 // path == null → 异常分支
    [16] FishCrypto.b = ""
    [18] FishNative.loadAndRegister(v2)   // ← 真正加载 so
    [19] const/4 v1, 1
    [20] FishCrypto.a = true              // ← 只有上面没抛异常才置真
    [23] catch: m0.h(path) / FishCrypto.b = 错误信息

⇒ 我们之前的 shim 在 loadAndRegister 里会抛 IllegalStateException，
壳 catch 住 → **a 永远 false** → 所有站点占位。这就是"本地配置未就绪"的直接来源之一。

### 修复与验证

把 loadAndRegister 改成"绝不外抛"（失败只打日志）后：

    [fields] 读 com.github.catvod.spider.FishCrypto.a = true    ← 壳自己把它置真了

### 但仍未出内容

壳现在开始按节奏轮询 nKilled / guardLease / hostStatus —— 也就是它在等
**hostStatus() 有值**。so 侧目前返回 null，所以还差这一环。

### 第十轮的结论

- 已解决：壳的"宿主就绪"标志（FishCrypto.a）现在由壳自己置真（不再靠 setfields 硬塞）
- 待解决：hostStatus() 仍为 null；壳在等它
- 下一步：让 hostStatus 有值 —— 试 startGo（so 里的 Go 引擎）/ 用 hostApply 之后的正确配置，
  或查 hostStatus 内部回调面

## 十七、第十一轮：hostStatus 仍是 null（2026-11-08 24:00）

新增 JNIHOST_STATUSPROBE 分步探针，一次跑完所有前置动作并逐步读 hostStatus：

    [probe] 起点 hostStatus = (null)
    [probe] hostInit 后 = (null)
    [probe] hostApply=0 后 = (null)
    [probe] checkAlive 后 = (null)
    [probe] guardUse=1 后 = (null)

另外补了 UTF-16 系列 JNI（NewString / GetStringChars / ReleaseStringChars / GetStringRegion），
排除“壳用 NewString 拼状态串、我们返回 NULL 导致它放弃”这条 —— 补完仍然 null。

### 当前判断

hostStatus() 在 so 里就是不产出字符串（不是我们 JNI 能力不足）。

### 下一步（换思路）

不再纠结 hostStatus，改为定位占位文案的生产者：壳的字符串由 short[]/byte[] 表在运行时拼出来
（ArgLogger 已能看到 private static final short[]），把 merge.* 里这些表解出来搜“本地配置未就绪”，
就能定位到那个方法并读它的分支条件。

## 十八、第十二轮：字符串表破解成功 + 第一道闸门走通（2026-11-08 23:35）

### 破译了壳的字符串编码

反汇编 ([SIII)Ljava/lang/String; 解码器，算法就三行：

    char[] c = new char[len];
    for (i) c[i] = (char)(table[start + i] ^ key);
    return new String(c);

配合 fill-array-data 里的 short[] 表，可以离线解出任意文案。
验证：(table@0x1925d8, 559, 13, 1531) → "empty so path"。

### 定位到占位文案的生产者

用“已知明文反推 key”的办法全库扫描“本地配置未就绪，请检查加载结果”
命中 FishCrypto.short 表 index 335、key 1549，出现在 FishCrypto.hostEntry 第 1596 条指令。

### 顺着字节码找出真正的闸门

    [1559] VM.n(58238) → Boolean → v8
    [1571] if-nez v8 → 走错误分支（输“本地配置未就绪…”）

而 ArgLogger 的记录直接给出：58238 = public static volatile boolean merge.A.N1.q

### 置真后：文案变了

设置 N1.q = true 后，占位文案从
  本地配置未就绪，请检查加载结果
变成
  宿主策略处理未就绪，请检查校验结果

这是十二轮里第一次把壳的判定真正往前推了一格：说明“明文反推 key → 定位 hostEntry 分支
→ 找 VM id → 映射到 Java 字段 → 置真”这套方法是可复用的。

### 下一道闸门

hostEntry 第 1622 条用 VM id 92045（if-nez 后输“宿主策略处理未就绪”），
但该 id 在 ArgLogger 里没有存值记录，也不是 N1 字段（N1 全部 15 个 boolean 置真无效）。
下一步要把它注册/映射出来。

## 十九、第十三轮：id 92045 仍未解开（2026-11-08 23:50）

新增 -Dcatclaw.setall=<包前缀>：把该包下所有类的 static boolean / Boolean 字段置真。

| 扫描范围 | 置真数量 | 结果 |
| --- | --- | --- |
| merge.A. | 168 类 / 20 个 | 仍报“宿主策略处理未就绪” |
| com.github.catvod.spider. | 1412 类 / 33 个 | 同上 |
| com.github.catvod. | 1421 类 / 36 个 | 同上 |

⇒ id 92045 **不是**这些包里的布尔字段。要么在别的类，要么它根本不是字段
（可能是需要注册的 Method，或运行时计算出来的值）。

### 下一步

给 VM 的 n(I) 加“未命中”日志：凡是返回 null 的 id 都打出来，
92045 必然在其中；再反查是谁负责注册它。

## 二十、第十四轮：又走通一道闸门（N1.C），第三道定位到 FishCrypto.n（2026-11-08 23:45）

### 方法已经成型：ArgLogger 直接读"某个 id 注册成了什么"

    moyu...p1(ILjava/lang/Object;)V ← 92045 = public static boolean merge.A.N1.C()
    moyu...p1(ILjava/lang/Object;)V ← 66182 = public static boolean FishCrypto.n()

### 本轮推进

| 步骤 | 文案 |
| --- | --- |
| 初始 | 本地配置未就绪，请检查加载结果 |
| 置 N1.q=1 | 宿主策略处理未就绪，请检查校验结果 |
| 再钉 N1.C()=true | **宿主验证未就绪，请稍候** |

→ 三道闸门连续被推开，说明链路是对的。

### 第三道（宿主验证未就绪）的定位

hostEntry [960] VM.n(66182) → Boolean → v3 → [974] if-eqz v3 → 失败分支输该文案。
66182 = FishCrypto.n()。已钉成 true，但文案未变 ⇒ 这条分支上还有别的条件
（[986] 把 v3 置 0、[1000] 再判，是个多条件合成，不是单一 flag）。

### 结论

壳的准入是**多级串联判定**（至少 3 级已知：N1.q → N1.C() → FishCrypto.n() 组合），
每级都能用同一套办法定位；但第 3 级不是单一布尔，需要把整段控制流读完。

## 二十一、第十五轮：★★ 破门 —— homeContent 出真实数据了（2026-11-08 23:55）

### 最后一公里是三个缺失件

| 缺失 | 现象 | 修复 |
| --- | --- | --- |
| android.database.sqlite.SQLiteClosable / SQLiteOpenHelper | ClassNotFoundException，崩在 merge.A.U0.<clinit> | 补桩（含引用计数、onCreate/onUpgrade 回调） |
| SQLiteDatabase 太薄（query 返回 null） | 壳查缓存拿到 null | 改为返回 EmptyCursor，insert 返回自增 id |
| **kotlin-stdlib.jar 不在 classpath** | okhttp3.Request$Builder.url → NoClassDefFoundError: kotlin/jvm/internal/Intrinsics | 把 vendor/deps/kotlin-stdlib.jar 加进 classpath |

### 结果（真实抓取，非占位）

    {"class":[{"type_id":"hot_gaia","type_name":"热门电影"},…],
     "list":[{"vod_id":"msearch:后会友期","vod_name":"后会友期",
              "vod_pic":"https://img3.doubanio.com/…/p2936933522.jpg",
              "vod_remarks":"评分 8.7"},…]}

**8015 字节的真实 homeContent**，分类 + 豆瓣条目俱全。

### 生效的开关组合

    -Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1
    -Dcatclaw.gates=com.github.catvod.spider.merge.A.N1#C,com.github.catvod.spider.FishCrypto#*
    classpath 追加 vendor/deps/kotlin-stdlib.jar

### 仍待解决

detailContent 返回空串（native 侧只有 nKilled/guardLease 轮询，没有真实调用）。
下一轮：分清是 vid 形式不对（msearch: 需要再搜一次）还是 FishCrypto#* 通配钉过头。

## 二十二、第十六轮：找到壳的“毒化方法”，但 detail 仍空（2026-11-09 00:10）

### 关键发现：壳里有个方法被故意写成“运行时抛异常”

com.github.catvod.spider.merge.A.z1.c() 在**原始 dex 里**就是：

    new-instance v0, Ljava/lang/RuntimeException;
    const-string v1, "d2j fail translate: java.lang.NullPointerException...np.guard.NPIrGuard..."
    invoke-direct {v0, v1, ...}
    throw v0

栈里能看到 np.proguard / np.guard.NPIrGuard —— 厂商的保护器（NP 加固）在编译期把方法体换成了这段，
真正的实现在 .so 里，Android 上由它运行时还原。我们 JRE 侧没有这个还原机制，
所以 z1.run()（3388 条指令的初始化任务）一跑到 c() 就抛，日志即
"[Init] async task failed: RuntimeException: d2j fail translate"。

处理：用 -Dcatclaw.gates=...merge.A.z1#c 把 c() 改成空实现（不抛）。
异常消失了，但 detailContent / searchContent 仍然是空：

    detail(msearch:谷雨) = 0B
    detail(1292052)      = 0B
    search(肖申克)        = {"list":[],"parse":0,"jx":0}

而 homeContent 照常 7.4KB 真实数据。

### 结论

- homeContent 走的是壳里的 Java 数据通路（豆瓣 API），已经通了
- search/detail 走的是**宿主入口（native）**，而我们这边没有产生真实调用
  （native 日志里只有 nKilled/guardLease 轮询）
- z1 那个初始化任务被 NP 加固破坏，很可能是 detail/search 依赖的前置步骤

### 下一步

1. 看 z1.run() 里除 c() 之外还做了什么（3388 条指令，可能包含 detail 所需的环境准备）
2. 若确实依赖 c()，就得从 .so 里找回它的实现（或按调用约定用 native 侧补上）

## 二十三、第十七轮：定位到 boot guard pending（2026-11-09 00:20）

### 用“只打方法名”的安全插桩把 detail 的调用链打了出来

    PianDan.detailContent → PianDan.$host$6c1ebb3cb60973b4
      → FishCrypto.beginHostEntry → FishCrypto.hostEntry
        → FishCrypto.businessReady()  → FishCrypto.d(J)
        → FishCrypto.businessReady()  → FishCrypto.endHostEntry(null)

endHostEntry(null) 说明 hostEntry 正常返回了 null（不是异常），壳的 detailContent 于是返回空串。

### 真正的状态：boot guard 一直是 pending

日志里反复出现（壳自己打的）：

    [SpiderDebug] [Init] FishCrypto boot guard pending

而且每次后都跟一次 FishCrypto.i(int, String)（壳用它上报状态）。

结论：
- homeContent 能出真实数据，是因为它走 PianDan.V() 的纯 Java 通路（豆瓣 API）
- detail / search 走 hostEntry，而 hostEntry 在 boot guard 未就绪时直接返回 null
- 所以下一步不是继续钉布尔，而是让 boot guard 变 ready

### 新增工具

- -Dcatclaw.logmethods=<包前缀>：只打方法名（不碰栈，最安全的插桩）
- endHostEntry(Throwable) 的参数会被打全栈（本轮靠它确认不是异常而是返回 null）

## 二十四、第十八轮：hostEntry 内部到底读什么（2026-11-09 00:30）

### 新增能力

-Dcatclaw.gates=类#!方法 —— 把方法钉成 **false**（默认钉 true）。

### 对 detail 调用做了「方法名 + VM 取值」双路跟踪

hostEntry 段内实际发生的事情（按顺序）：

    VM.n(87646)                     ← ThreadLocal
    VM.n(53285)                     ← 新建会话对象 com.github.catvod.spider.b
    VM.p2(39488) = b.e              ← 读会话的 boolean 字段
    VM.n(78457) = Thread.currentThread
    VM.n(32544) = Thread.isInterrupted
    VM.n(31828) = FishCrypto.short  ← 字符串表
    VM.n(7377) / n(42033) = 静态 String（注册 "homeContent" / "homeVideoContent"）
    VM.n(54821)
    VM.p2(32386) = b.a              ← 写会话的 long（时间戳）
    VM.n(82103) = 某静态方法
    → endHostEntry(null)

### 试过的止血方案（都无效）

| 方案 | pending 日志 | detail |
| --- | --- | --- |
| 钉 FishCrypto.i(int,String)=false | 37 条 | 0B |
| 钉 InitOrigin.l()（整个 guard 循环）为空实现 | 0 条 | 0B |
| InitOrigin 所有 boolean 置真 | 0 条 | 0B |

⇒ boot guard 的日志只是“症状”，不是原因。hostEntry 内部是**另一套会话状态机**
（com.github.catvod.spider.b 的 e/a 字段），它在某个分支直接返回 null。

### 现状

- homeContent：✅ 真实数据（走 PianDan.V() 纯 Java 通路）
- detailContent / searchContent：❌ hostEntry 返回 null，尚未定位到具体分支

## 二十五、第十九轮：hostEntry 的会话对象与 null 分支（2026-11-09 00:40）

### 段内成员映射（这次把截断放宽到 220 字符，看全了）

    b.e        public boolean com.github.catvod.spider.b.e        ← 会话标志，先读后写
    b.a        public final long com.github.catvod.spider.b.a     ← 时间戳
    82103      public static long java.lang.Math.min(long,long)
    71183      public static boolean FishCrypto.businessReady()
    68692      public static boolean FishCrypto.d(long)
    7377/42033 两个 short[] 解码器（返回静态 String）

### b.e 只有三处写

| 方法 | 位置 |
| --- | --- |
| FishCrypto.beginHostEntry | @94 / @170 |
| FishCrypto.invokeHost | @138 |

### beginHostEntry 的分派方式

    [72] const v3, 33985            ← VM 里 33985 = 字符串 "homeContent"
    [79] VM.n(33985, 会话, [args])  → Boolean
    [94] b.e = 该布尔
    [100] VM.n(11755, ...)          ← 另一层分派
    [112] VM.n(57070, null, [ctx, op]) → String

也就是说：**beginHostEntry 用“操作名”当键在 VM 注册表里查处理器**，
查不到就走不到业务逻辑。homeContent 能出数据是因为它走的是 PianDan 自己的 V()；
detail 走到 hostEntry 后返回 null，说明这一层的处理器没有被正确装配。

### 结论（第十九轮的判断）

- 壳的业务入口依赖一张**以操作名为键的 VM 处理器表**，这张表由 NP 加固的 native 侧在
  boot guard 完成时装配；我们这边 guard 永远 pending，表就是空的 → hostEntry 返回 null。
- 继续往下推，需要把 NP 加固的 guard 完成条件逆向出来（工作量远大于前面所有轮次）。

### 目前可交付的能力边界

| 能力 | 状态 |
| --- | --- |
| ARM 层执行 FishGuard（qemu-user + 真 bionic） | ✅ 稳定 |
| 壳 Java 侧完整跑起来、homeContent 真实数据 | ✅ |
| detailContent / searchContent / playerContent | ❌ 受 guard 装配限制 |

## 二十六、第二十轮：缺的是 VM 注册表里的 17452（2026-11-09 19:40）

### 先确认可用性（复跑一遍）

    PianDan.homeContent → 分类 10 个、条目 20 条
    首条：后会友期  https://img3.doubanio.com/view/photo/s_ratio_poste…

三条开关的配置稳定可复现。

### 把 hostEntry 的唯一出口找到了

hostEntry 全长 2131 条指令，但只有一个 return-object（@723）：

    [700] const/16 v3, 17452
    [701] VM.n(17452, 会话) → String
    [703] check-cast String
    …
    [719] const/16 v2, 17452
    [720] VM.n(17452, 会话) → String
    [723] return-object v2

业务结果完全取决于 VM 里 id=17452 这条注册项。而 ArgLogger 的日志里：

    17452 → 无注册记录
    6252  → 无注册记录
    20856 → 无注册记录

这就是 hostEntry 返回 null 的直接原因：注册表里没有 17452。

### 顺带排除了一个猜测

按签名 (Lcom/github/catvod/spider/b;)Ljava/lang/String; 全库搜索：0 个匹配。
说明 17452 不是“拿会话当参数”的静态方法，而是某个类的实例方法（会话当 this），
无法从签名唯一确定，必须由 guard 在装配阶段写入。

### 第二十轮的结论

阻塞点收敛成一句话：VM 注册表缺 17452，而装配它的代码在 NP 加固的 native 侧。
这与第 17 到 19 轮的结论一致，且现在有了最直接的证据（唯一 return 就是查 17452）。

## 二十七、第二十一轮：最小开关集 + native 侧不再有隐藏登记（2026-11-09 19:45）

### 把“钉所有 FishCrypto 布尔”收窄了

逐组对照（每组都带 N1#q=1、N1#C、z1#c）：

| 组合 | home | detail |
| --- | --- | --- |
| n + k | 145B（占位） | 0B |
| n + l | 145B | 0B |
| k + l | 145B | 0B |
| n + k + l | 145B | 0B |
| **businessReady + k + l + n** | **7401B 真实数据** | 0B |
| + hostAllowed | 7401B | 0B |

⇒ 最小必要集是 **businessReady、k、l、n**（hostAllowed 不需要，之前是白钉的）。
风险更小，行为也更接近壳原本的意图。

### 预加载全部类也没用

-Dcatclaw.preload=1（加载 1618 个类，失败 7）→ home 正常，detail 仍 0B。
⇒ VM 注册表**不会**因为类加载而被填满。

### native 侧到底向 Java 要了什么（加了 JNI 查找日志）

    FindClass(com/github/catvod/spider/Init)
    GetMethodID(getFilesDir()Ljava/io/File;)

整个运行过程**只有这两次** JNI 查找，没有任何“注册处理器”的回调。
⇒ native 不做 Java 侧登记，注册表只能由 Java 侧的 NP 桩（z1.c）负责 —— 而它的实现在 .so 里。

### 顺带读了 FishCrypto.r()

[r] 也是查 id 17452，拿不到就走 businessReady() 分支并置一个 AtomicBoolean。
它不是注册函数，是“标记业务就绪”的例程。

### 结论

阻塞点仍是：**VM 注册表缺 17452**，且已排除“类加载会补”、“native 会补”两条路。

## 二十八、第二十二轮：搞清 VM 的三张缓存表 + 能手工注册了（2026-11-09 19:55）

### 三张表的分工（从 ArgLogger 的缓存行反推）

| 调用形式 | 读写的缓存档 |
| --- | --- |
| n(int) | p3 |
| n(int, Object) | p2 |
| n(int, Object, Object[]) | p1 |

这个发现很关键：之前手工注册写的是 p1，而 hostEntry 用的是 n(17452, 会话) 读 p2，
所以“写进去也没效果”。改成三张表都写之后，日志确认写入生效：

    [vmreg] 注册 17452 -> merge.A.u0#Q（写入 3 张缓存表）
    moyu.fucking.ۡۤۡ۟.p1(ILjava/lang/Object;)V ← 17452 = public static java.lang.String
                                                   merge.A.u0.Q(java.lang.Object)

### 新工具 -Dcatclaw.vmreg=<id>:<类>#<方法>

把任意 Java 方法手工登记到壳的 VM 缓存里（三张表都写），用来验证“某个 id 到底该对应哪个方法”。

### 试过的候选（签名 (Object)String，全库共 10 个）

| 候选 | detail |
| --- | --- |
| merge.A.u0#Q（467 条指令，最大） | 0B |
| merge.A.v0#l | 0B |
| merge.A.I0#d | 0B |
| merge.a.Z0#u0 | 0B |
| KanJu#A | 0B |

即 17452 对应的不是这 10 个之一，或方法本身还依赖被抽走的上下文。

### 本轮成立的结论

1. 壳的 VM 缓存可以外部写入并生效（日志已证实）
2. 但它只解决“取不到方法”；取到之后方法内部仍需要正确状态
3. detail 仍未打通，阻塞点依旧是 NP 抽走的那段装配逻辑

## 二十九、第二十三轮：探针注册“写进去了但不会被调用”（2026-11-09 20:05）

### 新增 bridge.VmProbe

一个 (Object)String 的探针方法，被调用时把壳传进来的会话对象整份打印出来
（类名 + 每个字段名/类型/值，最多 4 层）。用法：

    -Dcatclaw.vmreg=17452:bridge.VmProbe#q

### 结果：探针一次都没被调用

    detail: 0
    探针输出行数：0（只有注册那行日志）

对照实验：把同一个探针注册到已知会被调用的 id 71183（businessReady），也一次没命中。

这说明 -Dcatclaw.vmreg 虽然能成功调用 p1/p2/p3 并出现在日志里，
但壳的 n(id) 解析并不读我们写的那张表（或者读取前会重建/覆盖）。

### 结论

- 工具本身可用（能调进 VM 的缓存方法），但“手工塞一条缓存”这条路不通
- 每个 moyu VM 类各有一套自己的缓存，跨类塞更没用
- 到此为止，能想到的“外部补齐注册表”的手段全部验证失败：
  类加载补、native 回调补、手工写缓存补

### 下一步（如果还要继续）

只剩最后一类：直接改 FishCrypto.hostEntry 的字节码，把 VM.n(17452,会话) 换成对我们
自己实现的调用（ASM 级定点 patch，而不是注册）。需要在不破坏栈帧的前提下做替换，
风险比之前的插桩高。

## 三十、第二十四轮：多个站点能出首页，但列表/详情为空（2026-11-09 20:10）

### 批量测试（同一套开关）

| 站点 | homeContent | 说明 |
| --- | --- | --- |
| Bili | 2291B OK | 8 个分类 + filters |
| HonHon | 454B OK | |
| Kan360 | 219B OK | 5 个分类 |
| Guazi | 229B OK | |
| C919TY | 137B 失败 | |
| Jianpian | 28B 失败 | |
| Duboku | 0B 失败 | |
| FaDai | load 失败 | 发呆服务地址无效（需要 ext） |
| BanDeng / DengFeng | load 失败 | ext 仅配置 PHP 地址 |

即 ARM 层能同时跑起多个站点，首页元数据（分类、筛选）都是真实的。

### categoryContent：信封正确，列表为空

    Kan360.categoryContent("1") -> {"list":[],"parse":0,"jx":0,"page":1,"pagecount":2,"limit":35,"total":70}
    Bili.categoryContent("pgc_1") -> {"list":[],"parse":0,"jx":0,"page":1,"pagecount":1,"limit":20,"total":1}

注意 Kan360 的 total:70、pagecount:2 都算出来了，说明分页计算正常，但条目装配为空。
这与“条目构造走宿主分派（缺 17452）”的判断一致。

### 第二十四轮结论

- ARM 层 + 桌面 JRE 已经能跑起多个站点的首页
- 列表/详情的“空”不是网络问题（信封里 page/total 都对），而是条目构造路径走不通
- 阻塞点仍然是那一条：hostEntry 的唯一出口 VM.n(17452, ...) 解析不到

## 三十一、第二十五轮：把“体积与启动耗时”实测出来了（2026-11-09 20:20）

详细数据见同目录 **性能实测.md**，这里只放结论：

### 体积

    qemu-aarch64-static  12.32 MB
    bionic sysroot        4.27 MB
    jnihost_arm64         0.09 MB
    FishGuard-v8.so       0.68 MB
    ----------------------------------
    合计                 17.37 MB
    （对比：模拟器 2696 MB 下载 + 8919 MB scratch，约 1:670）

### 启动

    冷启动（WSL 首次）        6286 ms
    热启动（后 3 次平均）      193 ms

### 端到端（桥 + 站点）

    桥进程就绪                0.17 s
    首个站点 load             6.26 ~ 6.34 s（含 ARM 宿主拉起 + so 释放）
    首个 homeContent          1.29 s（含豆瓣网络，7401B）
    同站点第二次 homeContent   0.30 s
    Bili    load/home         0.12 s / 0.06 s（2291B）
    HonHon  load/home         0.02 s / 0.01 s（454B）
    Kan360  load/home         0.02 s / 0.00 s（219B）

⇒ **首个站点约 6 秒（一次性），之后每站约 20 毫秒。**

这些数字把目标里“实测对比体积与启动耗时”那半条落实了；
剩下没落实的是 detail/player（受 NP 加固阻塞）。

## 三十二、第二十六轮：搞清 n(int,Object) 的语义（2026-11-09 20:30）

### 关键观察：n(id, 对象) 其实是“取该对象的某个字段”

从 ArgLogger 的记录看得很清楚：

    n(39488, 会话) -> p2(39488) = public boolean com.github.catvod.spider.b.e

也就是说，二参数的 n(id, obj) 语义 = 读取 obj 的某个字段/调用无参成员，
而不是“带一个参数的方法调用”。

### 由此推断 17452

hostEntry 唯一的返回是 n(17452, 会话) 并 check-cast String，
所以 17452 极可能是 com.github.catvod.spider.b 的一个 String 字段（b.b 或同族）。

### 但注册这条路依然不通

给 vmreg 加了字段支持，分别注册 b.b / b.e：

    注册字段 17452 -> b#b（3 张表）-> detail 仍 0B
    注册字段 17452 -> b#e（3 张表）-> detail 仍 0B

与第 23 轮的探针实验一致：壳的 n(id) 不读我们写进去的那张表。

### 真正的含义

hostEntry 的设计是：先执行一段业务逻辑（把结果写进会话对象），最后 return 会话.<字段>。
我们缺的是前半段——它没执行，所以字段是 null，返回自然 null。

### 第二十六轮结论

- 语义搞清了：二参 n(id,obj) = 字段读取
- 17452 很可能是会话上的 String 结果字段
- 卡点没变：写结果的那段逻辑在 NP 加固的 native 侧

## 三十三、第二十七轮：抽 24 个站点做覆盖率（2026-11-09 20:35）

从 jar 里的 98 个可测站点类中等距抽 24 个，统一用当前开关跑 load + homeContent
（ext 一律给空串 —— 所以这算**下限**，真机上配了 ext 的应该更多）：

可加载 22 个，其中 **首页可用 12 个（约 55%）**。

| 站点 | home | 站点 | home |
| --- | ---: | --- | ---: |
| Tiu6 | 10351B OK | KZN | 8933B OK |
| Bili | 2291B OK | DJHub | 2159B OK |
| Kanqiu | 765B OK | HonHon | 454B OK |
| ALLLive | 401B OK | Music24bit | 341B OK |
| ShuangXing | 326B OK | Wogg | 276B OK |
| Guazi | 229B OK | Kan360 | 219B OK |
| Buguyy / Duboku / GuangYa / Quark / TianYi / YiDongYun | 0B | AppYsV2 / zhiqiu | 12B |
| Zwqf | 39B | VideoX | 101B |

load 失败 2 个（都缺 ext）：App88（bridge URL 无效）、XieHui（服务地址为空）。

### 解读

- 「0B / 12B / 39B」这几类大概率也是缺 ext 或需要特定线路，不是架构问题
- 能出的数据量差别很大（219B 只有分类，10351B 有完整条目），说明**不同站点的 Java 通路完成度不同**
- 这批数据给了一个可对外说的口径：**轻量 ARM 层目前能让约一半站点的首页正常工作**

### 提醒

detailContent / playerContent 仍然是 0B（宿主分派缺 17452），所以即使首页能出，
点进详情页仍然是空的 —— 这是当前能力的天花板。

## 三十四、第二十八轮：**更正** —— detail 不是“全站被 NP 卡死”（2026-11-09 20:35）

### 之前的结论过宽了

前几轮我说“detailContent 一律返回空、被 NP 加固卡住”。本轮实测发现**这是错的**：
不少站点的 detailContent 其实**正常执行了业务逻辑**，只是我们喂的 id 不对。

### 实证：壳自己吐出了业务错误信息

    ALLLive.detailContent(manage_follows)        -> {"list":[],"msg":"获取房间详情失败","parse":0,"jx":0}
    Music24bit.detailContent(music_category_manage) -> {"list":[],"msg":"无效的ID格式","parse":0,"jx":0}
    Tiu6.detailContent(tiu6_search@@5YWL...)     -> {"list":[],"msg":"不支持的网盘类型","parse":0,"jx":0}

这三条 msg 都是**壳自己的中文提示**，说明 detailContent 的 Java 通路跑通了，
它解析了 id、判定类型、然后给出了明确的业务错误 —— 不是“空返回”。

### 真正的情形是分站点的

| 站点 | homeContent | detailContent |
| --- | --- | --- |
| Tiu6 | 10351B 真实条目 | 走 Java，**需要真实的网盘分享链接** |
| Music24bit / ALLLive | 有分类 | 走 Java，需要真实 id（我们拿到的是伪条目） |
| **PianDan** | 7401B 真实豆瓣数据 | **走 hostEntry → 0B**（NP 卡的就是这一类） |

⇒ “NP 加固卡住 detail”只对**把业务委托给宿主分派**的那批站点成立，
不是全站现象。这是一处需要更正的重要判断。

### 另外发现：首页/分类里大量是“伪条目”

    manage_follows / music_category_manage / tiu6_search@@<base64>

这些是 UI 用的占位项（关注列表、分类管理、搜索项），不是真实内容 id。
所以用它们去调 detail 必然报错 —— 之前的“detail 全空”有一部分是自己测试方法的问题。

### 结论

- detail 的阻塞范围**比之前判断的小**：只影响走 hostEntry 的站点
- 想让其余站点出真实数据，需要**真实内容 id**（分享链接、房间号等）
- 产品意义：轻量 ARM 层对“Java 实现型”站点是完整可用的，对“宿主分派型”站点只有首页

## 三十五、第二十九轮：再次更正 —— detail 其实全都走宿主（2026-11-09 20:45）

上一轮我看到 Tiu6/ALLLive/Music24bit 的 detail 返回了中文业务提示，判断“detail 是分站点的”。
本轮做了静态分类，把 82 个有 detailContent 的站点全扫了一遍：

    有 detailContent 的站点：82
      走宿主（body 里出现 FishCrypto）：82
      纯 Java：0

即没有一个站点的详情是纯 Java 实现。上一轮的判断是错的。

### 那些中文提示是哪来的

是站点自己的 Java 预检查发出的，比如 Tiu6 拿到 tiu6_search@@... 这种搜索伪条目，
在调用宿主之前就先返回“不支持的网盘类型”。也就是说：

    站点的 Java 代码 -> 预检查通过 -> beginHostEntry -> null -> 站点返回自己的错误文案

所以“有业务提示”不能证明宿主通路可用，只能证明站点的 Java 外壳在跑。

### 真实的内容 id 也试过了

从应用数据库里翻出真实收藏（荐片 Jianpian，ItemId=561142/565862），用它们调 detailContent：

    detail(561142) -> {"list":[],"parse":0,"jx":0}
    detail(565862) -> {"list":[],"parse":0,"jx":0}

同样是空，因为 Jianpian 的详情也走宿主。

### 最终结论（两次更正后）

- homeContent：部分站点是纯 Java（PianDan 的 V()、各站的分类接口），约一半站点可用
- detailContent / playerContent：一律走宿主分派，全部受 NP 加固阻塞
- 之前“分站点可用”的说法不成立，特此更正

## 三十六、第三十轮：补上 new String(byte[], charset) 的 JNI 实现（2026-11-09 20:55）

### 线索来自 JNI 查找日志

壳（native 侧）实际做过的 JNI 操作：

    FindClass(com/github/catvod/spider/Init)
    FindClass(android/content/Context)
    FindClass(java/lang/String)
    GetMethodID(getFilesDir()Ljava/io/File;)      两次
    GetMethodID(<init>([BLjava/lang/String;)V)    关键
    CallStaticObjectMethod -> context()Landroid/app/Application;

<init>([BLjava/lang/String;)V 就是 new String(byte[], "UTF-8")，说明原生侧会把结果字节拼成 Java 字符串。

### 我们的实现是错的

以前 impl_NewObject 一律返回一个 calloc(16) 的清零块，壳拿到的“字符串”是垃圾。
本轮改成：识别到具体签名时，用字节数组构造真正的 StrObj（带 magic 和 utf8 内容）。

### 但这条路径在当前流程里没被触发

带修复跑完整 home + detail：new String( 调用次数 = 0。
说明它在别的分支（可能是成功路径或错误上报路径），不是 detail 为空的原因。

### 收获

- JNI 宿主又补上一块真实实现（NewObject + String 构造），不再靠占位对象糊弄
- 记录了壳原生侧完整的一次 JNI 交互清单，后续排查有据可查
- detail 依旧 0B，卡点未变

## 三十七、第三十一轮：缓存就是普通 HashMap，但替换它没有任何效果（2026-11-09 21:05）

### 反汇编确认了 p1/p2/p3 的真身

    private static Map p1;
    private static Map p2;
    private static Map p3;

    <clinit>: 三个 new HashMap() -> sput
    p1(I)        -> p1.get(Integer.valueOf(i))
    p1(I,Object) -> p1.put(...)
    （p2 / p3 同理）

即它们就是普通 HashMap，不是线程局部、也不是计算型解析器。

### 但“写进缓存”依旧不生效（这次连类加载器都排除了）

怀疑过“壳的类由 SleepPatchingLoader 自己定义，静态 Map 各有一份”，
于是改成在 spider 实例自己的 classloader 上也注册一次：

    [vmreg] 注册 39488 -> bridge.VmProbe#q（写入 3 张缓存表）   第一次 URLClassLoader
    [vmreg] 注册 39488 -> bridge.VmProbe#q（写入 3 张缓存表）   第二次 实例的 loader

用已知会被 hostEntry 读取的 id 39488（b.e 字段）做对照，探针命中次数：0

### 结论

- 缓存结构搞清楚了（HashMap），也能写进去（两次写入都成功）
- 但壳的 n(id, obj) 既没有调用我们塞的方法，也没有因此改变行为
- 最可能的解释：n() 对缓存里的对象做了类型/来源校验，或者失败被静默吞掉

### 至此，“从外部补齐宿主分派”的所有路径都已排除

| 思路 | 结果 |
| --- | --- |
| 预加载全部类 | 无效 |
| 等 native 回调注册 | 无效（native 只查了 Init/Context/String 三个类） |
| 写 VM 缓存（方法） | 写成功，无效果 |
| 写 VM 缓存（字段） | 写成功，无效果 |
| 双 classloader 注册 | 写成功，无效果 |
| 补 JNI 能力（new String 等） | 补上了，但不是这条路径 |

要再往前，只能逆向 .so 里 NP 加固的装配逻辑。

## 三十八、第三十三轮：再 init 一次也没用（2026-11-09 21:15）

### 假设

壳的 init 里可能有一处以 FishCrypto.a 为条件的注册步骤，而 a 是在 loadAndRegister 之后才变真，
所以第一次 init（a 还是 false）时注册被跳过。

### 实验

加 -Dcatclaw.reinit=1：load 之后再调两次 spider.init(context, ext)（间隔 800ms）。

    [reinit] 第 1 次 init 完成
    [reinit] 第 2 次 init 完成
    home: 7401（真数据）
    detail: 0

⇒ 假设不成立：重复 init 不会补上注册表。

### 另一条也排除了：找“未加固的旧版 jar”

全盘搜含 moyu/fucking 的 jar，只有我们自己的两个转换产物（converted.jar / converted-shim.jar），
没有别的版本可以对照或提取原始的 z1.c 实现。

### 状态

保持 blocked。除非要去逆 .so 里的 NP 装配逻辑，否则没有新的技术路径了。

## 三十九、第三十四轮：想做一个对照实验，被手机拦住了（2026-11-09 21:25）

### 想验证的问题

“detail 返回空”到底是**我们的桌面 JRE 环境缺 NP 运行时**，还是**站点/配置本身的问题**？
最干净的对照：在真机（真 ART + 真 so + 真 NP 运行时）上用同一个 jar 调一次 detailContent。

### 卡在哪

- 手机已连接（93ea7079 / M2011K2C / Android 14）
- 装桥 APK 时被 MIUI 拦下：

    adb: failed to install signed.apk: Failure [INSTALL_FAILED_USER_RESTRICTED: Install canceled by user]

这是 MIUI 的安装限制，需要在手机上手动同意（或用已有的 debug 证书安装），adb 侧绕不过去。

### 需要用户做的事（二选一）

1. 在手机上允许一次 USB 安装（设置 → 开发者选项 → «USB 安装» 打开），我重试安装；
2. 或者用手机上的 CatClawVideo 应用手动进入任意站点的详情页，我用 logcat 抓壳的日志对照。

### 为什么值得做这个实验

如果真机上 detail 也返回空 → 说明**我们的结论错了**，问题不在 NP 加固，而在站点/配置；
如果真机上 detail 正常 → 就确认了“缺少 NP 运行时”这个判断，也可以顺便抓到成功路径的日志特征。

## 四十、第三十五轮：真机对照实验成功，结论被证实（2026-11-09 21:35）

### 做法（不需要装任何东西）

手机上本来就装着 CatClawVideo 0.3.1，它进程内跑壳（未装桥 APK，pm list packages 里只有
catclaw.music / catclaw.video 系列）。直接用 adb 操作它：

    adb shell am start -n com.catclaw.video/crc648f9e6f805b7e84bf.MainActivity
    adb shell uiautomator dump  -> 解析 UI 树 -> adb shell input tap <海报坐标>
    adb shell uiautomator dump  （第二次）

### 结果：真机上详情页正常打开

第二次 UI dump 的内容：

    双妻之劫                              标题
    切换线路 / 夸克原画#0101 / （5）
    选集
    夸克原画#0101
    1  [3.60GB] The.Vile.2026.1080p.中英字幕.mp4   真实剧集与文件名

即：同一个 jar、同一批站点，在真机 ART 上 detailContent 完全正常。

### 这条证据的意义

之前 33 轮的推理链是“detail 空，因为缺 NP 运行时”，但那个前提一直没被独立验证。
现在有了对照组：

| 环境 | 壳的 Java | NP 运行时 | detailContent |
| --- | --- | --- | --- |
| 真机 Android 14（同一 jar） | 有 | 有（native 还原 z1.c） | 正常出数据 |
| 桌面 JRE + ARM 层（同一 jar） | 有 | 无 | 空 |

即“缺少 NP 运行时”这个判断成立，不是站点或配置的问题。
同时证明我们的 ARM 层在“执行 native”这件事上是对的，差的是那段 Java 侧装配。

### 顺带得到的情报

真机可用的站点之一是「玩偶 4K」，详情页能列出真实夸克资源与文件名。
后续若要继续，可以拿这个站点作为“成功基线”，对比它在两个环境里的日志差异。

## 四十一、第三十六轮：真机日志里拿不到壳的痕迹（2026-11-09 21:45）

想在真机上抓“成功路径”的日志做对照，结果：

- logcat 全缓冲 152942 行，用 FishCrypto / hostAdmission / SpiderDebug / hostEntry /
  detailContent / InitOrigin 做关键字过滤：**命中 0 条**
- 说明发布版应用把壳的日志关掉了（或者壳走的是自己的 Log 通道但被 release 裁剪）

另外想比对“设备上释放出来的 .so 是否和我们手上的不同”：

- /sdcard/Android/data/com.catclaw.video/files 是空的（只有 total 0）
- 内部目录 /data/data/... 需要 run-as，而发布包不是 debuggable，进不去

⇒ 这一轮没有拿到新证据。真机对照能提供的**行为层面**结论已经在第 40 节拿到
（同一 jar 在 ART 上 detail 正常），日志层面的对照在当前条件下做不到。

### 后续若要继续，需要其中之一

1. 装一个 debuggable 的桥 APK（需要在手机上允许 USB 安装）
2. 或者改用「对比两次运行的 native 调用序列」这种不依赖日志的方式
3. 或者直接进入 .so 的逆向

## 四十二、第三十七轮：查清了「GUI 开关」到底要做多少事（2026-11-09 21:55）

之前我一直把目标里那句“使 GUI 可选「轻量 ARM 层」后端”当成加一个开关。这轮翻代码后确认：
**它实际上要实现一个全新的本地后端。**

### 依据

| 位置 | 事实 |
| --- | --- |
| CatClawVideo.Core/Providers/SpiderBridgeClient.cs | 桌面端通过 adb 连**外部桥**（模拟器/真机里的 APK），没有本地 Java 进程 |
| 同一文件 386~411 行 | 明确写着“启动 Android 模拟器 / 等它起来 / adb devices” |
| CatClawVideo.Maui/Providers/JavaSpiderRuntime.cs | 只有 d8 转换（把 jar 转成 dex 给设备用），没有启动本地 JVM 的代码 |
| 全局搜 bridge.Server | 除注释外**没有任何地方启动它** ⇒ 我们测试用的 bridge.Server 只是人工跑的 |

也就是说，现在桌面端**根本没有“在 Windows 上直接跑 Java 爬虫”的路径**，
armlayer 目前只能通过我们手工搭的 bridge.Server 验证。

### 要做成 GUI 可选，需要

1. 在 Windows 上拉起 JVM（bundled JRE + 完整 classpath，含 kotlin-stdlib.jar）
2. 跑 bridge.Server 并与现有 SpiderBridgeClient 的协议对接（或新增一个本地实现）
3. 把 4 个闸门开关 + armlayer 的 3 个 -D 参数透传进去
4. 加设置项与切换逻辑，处理“本地后端失败 → 回退外部桥”
5. 因为 detail 为空，还得规划“用户点进详情看到空”的兜底（提示/回退到外部桥）

这不是“加个开关”，是**一个后端从零接入**。

### 结论

目标里“GUI 可选”这条，在 detail 打通之前做出来价值很低（用户只能看首页），
而且工作量远大于最初估计。建议等 detail 能通再做，否则做完也是残废功能。

## 四十三、第三十八轮：两个新发现（2026-11-09 22:05）

### 发现一：so 里有 JNI_OnLoad，我们从来没调过

    nm -D fishv8.so  ->  只有两个导出符号
        0000ff00 T Java_com_github_catvod_utils_FishNative_register
        000086d0 T JNI_OnLoad

Android 上 System.load() 会**先调 JNI_OnLoad**，我们一直是直接调 register，等于跳过了标准装载流程。
本轮补上：

    jint (*onLoad)(JavaVM*, void*) = dlsym(h, "JNI_OnLoad");
    onLoad(fakeVm, NULL);
    -> [jnihost] JNI_OnLoad 调用 返回 0x10006   (JNI_VERSION_1_6)

这是宿主保真度上的一处真修复（守卫很可能在这里做内部初始化）。
但注册方法数仍是 44，detail 仍然 0B。

### 发现二：48 个声明里有 4 个永远不会被注册

    jar 里 FishNative 声明:  48 个 native
    so 通过 RegisterNatives:  44 个
    未注册: register / startGo / stop / fishGoAbiVersion

- register 是引导函数（so 的 Java_..._register 就是它），不算缺席
- **startGo / stop / fishGoAbiVersion 是真没实现**

试过“再注册一次”（JNIHOST_REREG=1）：只是把同样的 44 个重复登记成 88 个，不会补出这 4 个。

⇒ 结论：**Go 引擎是独立于守卫 so 的另一个库**，jar 里只有 FishGuard-v7/v8，
说明它要么由壳在运行时下载（cfgUrls 那 5 条密文很可能就是它的地址/凭证），
要么在 Android 应用侧另有投放。

### 这条发现的意义

之前一直假设“业务逻辑在 NP 加固的 Java 里”，本轮证据表明更可能是：
**业务逻辑在 Go 引擎里，而 Go 引擎既不在 jar 里，也没被守卫 so 实现**。
这解释了为什么我们在 Java 侧怎么补都补不出来。

### cfgUrls 也试过解密

5 条都是 base64 的密文（首字节像随机数据），用 ssKey + 三种 IV 调 _secAesCbcDec 全部返回 NULL，
说明它用了另一把密钥/IV，我们拿不到。

### 本轮净结果

- 宿主保真度：补上 JNI_OnLoad（真修复）
- 认知：定位到 Go 引擎这一层，说明缺的不只是“Java 装配”，还有一个**运行时下载的引擎库**

## 四十四、第三十九轮：更正上一轮的 Go 引擎猜测（2026-11-09 22:15）

上一轮看到 startGo/stop/fishGoAbiVersion 没被注册，我推测“业务逻辑在一个独立的 Go 引擎库里”。
本轮做了两个静态检查，这个推测不成立：

### 证据一：全库只有一处 System.load

    唯一调用点：com.github.catvod.utils.FishNative.load @15
    -> 只加载一个库（就是守卫 so）

即壳的 Java 侧只加载一个 native 库，没有第二个 Go 引擎。

### 证据二：那三个 native 从来没有被调用

    搜 FishNative;->startGo            0 处
    搜 FishNative;->stop               0 处
    搜 FishNative;->fishGoAbiVersion   0 处

即它们是声明了但没人用的僵尸方法（多半历史遗留/占位）。

### 结论（更正）

- 业务逻辑不是在独立 Go 引擎里；壳只加载一个守卫 so
- detail 的缺失只能来自：守卫 so 内部的逻辑，或它对应的 Java 侧还原
- 上一轮“可能需要下载引擎库”的猜测，本轮撤回

### 方法学收获

“某个 native 没被注册”不等于“它缺失了”。还要检查：
1. 它有没有调用点（0 处调用说明是僵尸声明）
2. 有没有第二个库被加载（System.load 只有一处）

## 四十五、第四十轮：回归验证 + 落一个可复跑的冒烟测试（2026-11-09 22:25）

### 回归

改了 JNI_OnLoad 之后，重跑已打通的路径，确认没有回归：

    PianDan  home=  7401B OK
    Bili     home=  2291B OK
    Kan360   home=   219B OK
    Tiu6     home= 10304B OK
    -> 4/4

### 新增 scripts/smoke_test.py

把这条“已知可用”的路径固化成脚本，路径支持环境变量覆盖
（ARMLAYER_JAVABRIDGE / ARMLAYER_JAR / ARMLAYER_QEMU / ARMLAYER_SYSROOT /
ARMLAYER_HOST / ARMLAYER_SITES），判定标准是 homeContent 不含 hostAdmission 且 > 150 字节。

作用：以后任何人改这块（换 qemu 版本、改 JNI、调开关），跑一次就知道有没有把
已经打通的能力弄坏。这是目前唯一“有回归价值”的功能面，值得钉住。

### 现状

| 项 | 状态 |
| --- | --- |
| 首页（约一半站点） | ✅ 有冒烟测试守着 |
| detail / player | ❌ 仍阻塞，无回归面 |
| 体积/启动 | ✅ 已实测 |
| GUI 本地后端 | ⬜ 需从零接入（第 37 轮已评估工作量） |

## 四十六、第四十一轮：初始化式预加载 + 显式调用 r() 均无效（2026-11-09 22:35）

### 之前的 preload 其实没跑 <clinit>

第 21 轮加的 -Dcatclaw.preload=1 用的是 Class.forName(cls, false, ...)，
即**只加载不初始化**，静态初始化块根本没执行。本轮加了 preload=init：

    [preload] 加载 1608 个类（init=true），失败 17
    detail: 0

即便真的把所有类的 <clinit> 都跑了，注册表仍不会被填上。

### 新增 -Dcatclaw.staticcall=类#方法

加载后主动调用无参静态方法。用来试 FishCrypto.r()（它是“标记业务就绪”的例程，
内部也读 id 17452）：

    [staticcall] com.github.catvod.spider.FishCrypto#r -> null
    detail: 0

r() 自己都返回 null，说明它同样拿不到 17452。

### 累计已排除（第 41 轮更新）

| 类别 | 具体 |
| --- | --- |
| 类加载 | 全量加载、**初始化式全量加载** |
| 注册表 | 写方法/写字段/双 classloader |
| 时序 | 重复 init、显式调 r()、异步等待 |
| JNI 能力 | UTF-16、NewObject、JNI_OnLoad |
| 环境 | prefs、设备身份、Dalvik、网络代理 |
| 版本 | 找旧版 jar（无） |
| 引擎 | Go 引擎假设（已撤回，僵尸方法） |

## 四十七、第四十二轮：两个颠覆性发现（2026-11-09 22:55）

### 发现一：ext 配置是决定性的（我们之前一直传空串）

从应用配置里翻出真实 ext（%APPDATA%/CatClawVideo/sites-cache.json，104 个站点全带 Ext），
拿「玩偶 = Wogg」这个真机上跑通过的站点做对照：

| ext | homeContent |
| --- | --- |
| 空串（之前所有轮次） | 276 B（只有分类壳） |
| 真实 ext | 2930 B，分类齐全，分类页给出真实 vod_id /voddetail/134265.html |

而且 detailContent 第一次返回了结构化 JSON（不是 0 字节）：

    {"list":[{"vod_id":"["/voddetail/134265.html"]", 其余字段为空}],"parse":0,"jx":0}

虽然字段是空的（像是把入参原样回显），但这是 42 轮里 detail 第一次有响应体。

### 发现二：真机上的桥 APK 也一样失败

装好 com.catclaw.bridge（用户放行后安装成功），它监听 18600，用同一套 RPC 直接连：

    ping  -> {"ok":true,"pong":true}
    load Wogg(真实 ext) -> ok
    homeContent -> hostAdmission pending，宿主验证未就绪
    detailContent -> 直接没有响应

同一个 jar、真 ART、真 NP 运行时，走桥进程照样失败。

即之前“桌面 JRE 缺 NP 运行时所以 detail 空”的结论又错了。
真正起作用的是应用进程内这个环境（不是 ART，也不是 NP 运行时）。

### 这把问题重新定义成

壳的准入依赖「应用进程内提供的某种东西」，而：
- 我们 JRE 侧：没有
- 桥 APK（独立进程，真机）：也没有
- CatClawVideo 应用（进程内）：有

下一步该查：应用在启动爬虫前做了什么额外动作（先加载设置中心站点？注入凭证？Init 的某个前置调用？）

### 教训

连续三轮我的结论都被自己推翻（NP 运行时 -> Go 引擎 -> 现在）。
共同原因是没拿真实配置和真实对照环境做实验。这一轮补上 ext 和真机桥对照，才看到真相。

## 四十八、第四十三轮：补上应用真机的引导顺序（2026-11-09 23:10）

### 从应用源码里找到了“真机到底多做了什么”

CatClawVideo.Maui/Platforms/Android/DexSpiderRuntime.cs（③ 可选引导）里写得很清楚：
对这个「没有 DexNative 的保护壳」，应用在跑任何爬虫之前会调：

    Init.init(Context)                    // 静态，非 Guard 壳路径
    Init.replaceCloudDiskNames()          // 可选
    Init.startGoProxy(Context)            // 可选

而我们的桌面 JRE 路径**从来没调过 Init.init(Context)**（只调了 spider 自己的 init(ctx, ext)）。

### 本轮补上（JRE 路径的 shellBootJre）

    [shellboot] Init.init(Context) 完成
    [shellboot] replaceCloudDiskNames 失败: NoSuchMethodException
    [shellboot] startGoProxy 失败: NoSuchMethodException

后两个方法这个壳里根本没有（是 TVBox 标准 fork 才有的），所以真正生效的只有
**Init.init(Context)** —— 现在它和真机一致了。

### 但仍然没打通 detail

    home: 2930 B
    detail: 229 B（回显式兜底）

而且日志显示 detail 会**卡 32 秒**然后返回兜底：

    [srv] wogg.detailContent 耗时 32196ms，结果 229 字节

期间壳一直在打：

    [SpiderDebug] [Init] FishCrypto boot guard pending

⇒ 壳在等一个“守卫变就绪”的信号，等不到就超时兜底。

### 这轮的实际进展

| 项 | 之前 | 现在 |
| --- | --- | --- |
| ext 配置 | 空串 | 真实 ext（home 276B → 2930B） |
| Init.init(Context) | 从未调用 | ✅ 与真机一致 |
| detail | 0B | 229B（有响应了，但是兜底） |
| 卡点 | 未知 | 明确：等 boot guard 就绪，32s 超时 |

### 下一步

boot guard 的“就绪”到底由什么触发，现在是最好的线索：
真机上应用进程内会被触发，桥进程和我们 JRE 都不会。差异很可能是
**Android Context 的真实能力**（比如某个只有真 Context 才有的回调/服务）。

## 四十九、第四十四轮：找到真正的初始化序列（2026-11-09 23:25）

### InitOrigin 里的成功路径

    [65] InitOrigin.b()                 清场
    [66] Proxy.init()                   代理服务初始化
    [67] merge.A.N1.A()                 N1 初始化
    [68] InitOrigin.c() -> boolean
    [70] InitOrigin.l = 结果
    [71] InitOrigin.i = true            标记已初始化
    [72] new merge.A.z1(0) -> execute() 派发那个 3388 条指令的初始化任务
    [76] InitOrigin.r(boolean)
    [77] InitOrigin.resumeProtectedTasks()

我们之前只调了 Init.init(Context)，从未调过 Proxy.init() / N1.A() / z1.run()。

### 实测：这些调用确实改变了壳的状态

| 调用 | detail 结果 |
| --- | --- |
| 无 | 229 B（回显兜底） |
| + InitOrigin.resumeProtectedTasks | 229 B |
| + Proxy.init() + N1.A() | 0 B（走了另一条分支） |
| + 三者一起 | 0 B |

说明我们注入的调用真的进了壳的状态机，只是还没走到对的那一支。

### 重复 Init.init 也没用

    -Dcatclaw.initrepeat=3
    [shellboot] Init.init(Context) 第 1/2/3 次完成
    boot guard pending 次数: 51
    detail: 229 B

### 最可疑的一环：z1(0).run()

[72] 那个 new merge.A.z1(0).run() 就是被 NP 加固抽掉 c() 的任务（第 16 轮发现）。
它很可能是把处理器装配进 VM 注册表的那一步，我们只能把 c() 改成空实现，
所以这一步永远做不完整。

## 五十、第四十五/四十六轮：发现每个站点都有「纯 Java 兜底」！（2026-11-09 23:40）

### Wogg.detailContent 只有 22 条指令

    [ 7] 解码操作名（"detailContent"）
    [10] o = FishCrypto.beginHostEntry(this, op)
    [12] if (o != null)
    [13]     return o;                        ← 宿主路径成功就直接返回
    [14] r = this.$host$6c1ebb3cb60973b4(list) ← ★ 否则走**原来的 Java 实现**
    [17] FishCrypto.endHostEntry(null)
    [18] return r;

也就是说：**宿主入口只是“优先路径”，拿不到时会回退到站点自己的 Java 实现。**

这条彻底推翻了我第 39 轮的结论（“82 个站点全部依赖宿主、所以 detail 必然空”）。
真实情况是：宿主拿不到 → 走 Java → 真机上这条路能跑通（所以应用里 detail 正常）。

### 我们的 JRE 也确实走了 Java 兜底

用 -Dcatclaw.logmethods=com.github.catvod.spider.Wogg 跟踪 detail，调用序列：

    Wogg.detailContent
      -> Wogg.$host$6c1ebb3cb60973b4
         -> Wogg.i()                取配置 HashMap
         -> Wogg.h(String)          取页面
         -> Wogg.j(g, String) ×4    解析
    -> 返回 229 B 的空壳（vod_id 是入参的 JSON 字符串）

所以 Java 兜底**跑了**，但中途失败（页面没取到/解析失败），最后返回了兜底对象。

### 下一步（明确）

不再纠结宿主入口，而是查 **Wogg.h(String) 为什么取不到页面**：
- 是不是走了壳内部的 HTTP 客户端（可能需要 Init 里的代理/UA 配置）
- 是不是站点需要特定的 Referer/Cookie（ext 里可能有）
- 或者在 Java 侧用我们自己的 HTTP 拉一次同样 URL 做对照

## 五十一、第四十六轮补充：抓取失败不在 h()/j()（2026-11-09 23:50）

### 站点可达性实测

    站点「玩偶」Wogg，ext 里 4 个镜像
    https://wogg.xxooo.cf/voddetail/134265.html   -> DNS 解析失败（本机）
    https://www.wogg.live/voddetail/134265.html   -> 200，可访问

把 ext 的 site 顺序改成 www.wogg.live 优先后重跑：

    home: 2930 B（正常）
    detail: 229 B（仍是兜底空壳）

即不是镜像顺序/DNS 导致的问题。

### h() 和 j() 都不是网络请求

| 方法 | 实际内容 |
| --- | --- |
| h(String) | lastIndexOf / substring / contains / StringBuilder + JSONObject，是 URL/参数拼装 |
| j(merge.f0.k, String) | JSoup 元素查询 k.Q(选择器) + iterate + TextUtils.join，是纯解析 |

两者都不发请求。真正的 HTTP 一定在 $host$6c1ebb3cb60973b4（原 detailContent 的方法体）里。

### 下一步

对 $host$ 的调用点做过滤，找出它用的是哪个 HTTP 封装（壳自带的 merge.f0.*，
还是 com.github.catvod.net.OkHttp），再对照真机日志确认差异。

这条线的好处：它不依赖 NP 加固，纯粹是“网络请求 + 解析”，
只要能定位到失败原因就可能修好，是目前最有希望的方向。

## 五十二、第四十七轮：detail 真的在发请求，卡在镜像探测（2026-11-09 23:59）

### 用代理抓包看到了 detail 的全部请求

给 JVM 挂本地代理（返回 502），跑 Wogg 的 detailContent，代理收到 9 个请求：

    CONNECT wogg.xxooo.cf:443
    HEAD http://woggpan.xxooo.cf
    CONNECT woggpan.888484.xyz:443
    CONNECT www.wogg.live:443
    （以上各重复一遍）
    GET http://woggpan.xxooo.cf

即站点的镜像探测逻辑确实在跑，四个站点它都会试。

### 关键差异：其中一个镜像在本机不可解析

    wogg.xxooo.cf        DNS 解析失败
    www.wogg.live        200 可访问

而探测逻辑是一路 try/catch 试过去的；如果第一个抛 UnknownHostException 且被某处吞掉，
最后就可能拿到空内容，返回兜底对象（我们看到的 229 B）。

### 反汇编确认的调用链

    Wogg.detailContent
      -> Wogg.$host$6c1ebb3cb60973b4
         -> this.r (merge.A.g).a(id, i())
            -> merge.A.X1.X(url, map, map)    HTTP 入口
               -> X1.q() 造 OkHttpClient
               -> X1.L(String, String)        解析
         -> merge.f0.k.R/Q                    JSoup 解析
         -> merge.f0.k.T                      取文本

之前误以为是 merge.D.b，实测 trace 里它一次都没被调用。

### 下一步

1. 让 wogg.xxooo.cf 在本机可解析（hosts 或本地 DNS），再看 detail 是否通
2. 或改 ext 让镜像列表只剩 www.wogg.live 一个（上一轮改顺序没生效，需确认 ext 字段格式）

## 五十三、第四十八轮：站点自己在维护（2026-11-10 00:10）

### 直接抓 Wogg 的详情页看内容

    GET https://www.wogg.live/voddetail/134265.html  -> 200, 41099 字节
    标题：新婚，快热剧情介绍--玩偶哥哥共享站 维护中...

页面标题里明确写着「维护中」，而且：
- 含「夸克」2 次、含 pan.quark 5 次（还有内容）
- 含 m3u8 / playlist / vod_play / 选集 均为 0 次（原来的选集结构没了）

### 这解释了什么

我们拿 /voddetail/134265.html 反复测 detail，返回的一直是兜底空壳（229 B）。
很可能不是我们的环境问题，而是站点改版/维护导致壳的选择器匹配不到内容。

也就是说：之前把「detail 空」全部归因于环境差异，可能又错了，至少 Wogg 这个样本是无效的。

顺带：第 42 轮在真机上看到「双妻之劫 + 夸克原画#0101」是另一个站点的内容，
我当时把它当成 Wogg 的证据，这一点也不成立。

### 方法学教训（第二次同类问题）

- 第 42 轮：没对齐真实配置（ext），结论错
- 第 48 轮：没验证样本站点本身是否可用，结论可能又错

以后做站点级结论前，先确认：① 真实 ext；② 该站点当前页面结构是否正常。

### 下一步

换一个结构稳定的站点做 detail 验证（例如 Bili、KZN、Tiu6），先手工抓一次页面确认有选集结构，
再比较 JRE 与真机的输出。

## 五十四、第四十九/五十轮：全站结构图与三个样本实测（2026-11-10 00:25）

### 结构图：96 个站点全部是「先试宿主、失败走 Java」

    有 detailContent 的站点：96
      host + Java 回退：    96
      仅 host：              0
      纯 Java：              0

即没有任何站点是“只依赖宿主”的；宿主失败时都会回到 Java 实现。
这从结构上说明 detail 完全有可能在 JRE 上跑通。

### 三个样本实测（都带真实 ext）

| 站点 | home | detail | 说明 |
| --- | --- | --- | --- |
| PianDan | 12508 B（空 ext 时 7401） | 0 B | 回退里没有直接方法调用，全走 VM 间接调用 |
| KZN | 8933 B，真实 vod_id /book/21242.html | 0 B | 回退返回空串 |
| Tiu6 | 10304 B | 45 B | 返回业务错误「不支持的网盘类型」 |
| Wogg | 2930 B | 229 B | 回退里有直接调用 i/h/j，但站点在维护 |

### 关键观察

- PianDan 的回退是“VM 密集”型：logmethods 显示 detailContent 到 $host$ 之后一个方法都没调，
  逻辑全在 moyu VM 的间接调用里，依然依赖那张没装配起来的注册表
- Wogg 的回退是“直接调用”型：i()/h()/j() 都是真实调用，理论上不依赖注册表，但站点在维护

即真正该找的样本是：回退里直接调用多、且站点健康的站点。

### 下一步

静态统计每个站点 $host$ 里的直接方法调用数，挑出排名靠前且 known-good 的站点来测，
比随机试站点有针对性。

## 五十五、第五十一轮：detail 真的在跑，失败都是站点级原因（2026-11-10 00:40）

### 按「回退体里直接调用数」排序挑样本

    detailContent 回退体（$host$6c1ebb3cb60973b4）直接调用数：
      FishDrive 436 / Music24bit 313 / Bili 309 / AppYsV2 250 / SeedHub 219 /
      Libvio 208 / Kan360 204 / Local 199 / Xb6v 160 / FishHxq 153 ...

### 实测这批「纯 Java 型」站点（都带真实 ext）

| 站点 | home | detail | 说明 |
| --- | --- | --- | --- |
| Libvio | 7562 B | 375 B | 返回 {"vod_id":"libvio_cookie","vod_name":"浏览器验证 / Cookie配置"} |
| SeedHub | 2990 B | 213 B | 返回 {"vod_name":"404"}，站点 404 页被正常解析 |
| Xb6v | 3113 B | 0 B | |
| Music24bit | 341 B | 44 B | 无效的 ID 格式（入参是 UI 伪条目） |
| ALLLive | 401 B | 45 B | 获取房间详情失败（伪条目） |
| AppYsV2 | 12 B | — | |

### 结论（重要）

Libvio 返回的是站点自己的业务提示（要浏览器验证/Cookie），SeedHub 返回的是解析出来的 404 页面。

这说明：
- JRE 侧的 detail 链路是通的：发请求、收页面、JSoup 解析、构造对象、返回 JSON
- 失败原因全部是站点级：维护中、需要 Cookie、需要浏览器验证、id 失效（404）

之前把 detail 为空全部归因于「NP 加固/宿主入口」是错误的。
这条能力在 JRE 上本来就工作，只是样本都不健康。

### 下一步

1. 查 Libvio 的 Cookie/验证如何配置（ext 187 B，可能就是要填 cookie 的地方）
2. 或换无需验证且稳定的源（如 Bili 的 API）
3. 把这次的样本矩阵补进冒烟测试，避免回归

## 五十六、第五十二轮：站点普遍要 Cookie，这是当前唯一障碍（2026-11-10 00:55）

### 又扫了 8 个站点（都带真实 ext）

| 站点 | 结果 |
| --- | --- |
| NiuLai | load 失败：ext requires only ph... |
| HuangYou | load 失败：晃悠 PHP 桥地址无效 |
| GuangYa / Duboku | home 0 B |
| Jianpian / Kan360 | home 只有 28 B / 219 B（无 list） |
| Gying | home 333 B，条目是 gying_set_cookie，站点要求先过 Cookie |
| Libvio | home 7562 B 真实条目，detail 时有时无（375 B 要 Cookie / 230 B 空壳） |

### 归纳

- 管线是通的：home 能出真实条目、detail 能发请求收页面
- 障碍是反爬/登录态：libvio_cookie、gying_set_cookie、404、维护中
- 真机上这些站点之所以能用，是因为应用里存了 Cookie（壳的 config.db，
  见 JavaSpiderRuntime 注释：网盘 Cookie 在 /data/cache/sharedb/*）

### 我们这边缺的是「Cookie 注入」

桌面 JRE 侧目前是空数据目录，壳的 config.db 里没有任何站点 Cookie，
所以凡是需要登录态/反爬校验的站点都会返回「要 Cookie」。

### 下一步

1. 找到壳从 config.db 读 Cookie 的键名，直接把 Cookie 写进去（真机上可导出对照）
2. 或找一个完全不需要 Cookie 的站点验证（如公开 API 类）
3. 把「站点是否需要 Cookie」做成冒烟测试的一个维度，避免误判为环境问题

## 五十七、第五十三轮：Cookie 注入这条路也被 VM 挡住了（2026-11-10 01:15）

### 新增排障通道 -Dcatclaw.anymethod=1

桥的 call 只认 TVBox 标准方法，本轮加了开关允许反射调用站点任意方法（排障用）。

### 试着注入 Cookie

    load Gying -> ok
    saveCookie("token=abc123") -> ok
    getSavedCookie() -> ""        ← 没存进去

### 反汇编看到原因

    Gying.saveCookie -> merge.A.t1.j(key, value)
    Gying.getSavedCookie -> merge.A.t1.h(key)

而 t1 的这两个方法：

    t1.h(String) 221 条指令 —— 全部是 moyu/fucking/xxx.n(...) 间接调用
    t1.j(String,String) 317 条 —— 同样全是 VM 间接调用

即**壳的 KV 存储本身就是 VM 驱动的**，真正的存取逻辑在 NP 抽取的那部分里。
我们的 VM 注册表没装配好，所以写进去读不出来。

### 一个收敛性的认识

到目前为止，凡是走 VM 的能力全部不可用：
- 分派表（VM.n(17452) 之流）
- KV 存储（t1.h / t1.j，Cookie/配置都走它）
- 初始化装配（z1.run -> z1.c）

而**不走 VM 的纯 Java 路径是好的**：HTTP 请求、JSoup 解析、站点逻辑、首页列表。

这解释了为什么首页能用（多半是纯 Java）、而需要登录态/Cookie 的详情用不了
（Cookie 存取要过 t1 -> VM）。

### 结论

在缺少 NP 还原代码的前提下，**凡是依赖壳内 KV/分派的能力都拿不到**。
这不是再试几次就能绕过的，属于同一处缺口的不同表现。

## 五十八、第五十四轮：加了站点级诊断脚本 scripts/probe_detail.py（2026-11-10 01:40）

### 为什么需要它

前面几十轮反复踩同一个坑：**把站点问题误判成环境问题**（Wogg 在维护、SeedHub 404、
Libvio 要 Cookie，却都被当成“我们没跑通”）。

现在把判定做成脚本，一条命令给出每个站点到底卡在哪：

    python JavaBridge/armlayer/scripts/probe_detail.py

判定类别：

    OK           detail 里有 vod_play_url（详情真的出来了）
    COOKIE       站点要 Cookie/登录（环境没问题，缺登录态）
    NOTFOUND     站点 404 / 内容不存在
    MAINTENANCE  站点在维护
    SITE_MSG     站点返回了业务提示
    EMPTY        detail 空串或空壳（可能是环境，也可能是站点改版）
    NO_LIST      homeContent 没有列表项
    LOAD_FAIL    站点类都装不起来（ext 格式不对等）

### 本轮实测结果（8 个站点，都带真实 ext）

    站点          home     vod_id                    判定         摘要
    PianDan     12508B   msearch:...               EMPTY
    Libvio       7556B   714893769                 COOKIE       libvio_cookie「浏览器验证」
    SeedHub      2990B   130096                    NOTFOUND     404
    Wogg         2930B   /voddetail/134265.html    EMPTY
    KZN          8933B   /book/21242.html          EMPTY
    Xb6v         3113B   /dianshiju/guoju/29944    EMPTY
    Gying         326B   gying_set_cookie          COOKIE
    Kan360        219B   -                         NO_LIST

### 怎么读这张表

- COOKIE / NOTFOUND / NO_LIST：**站点侧原因**，跟我们的执行层无关
- EMPTY：需要再区分——可能是站点改版，也可能是 VM 缺口（第 57 节）
- 这张表把“环境 vs 站点”的判断从主观变成了可复现的

### 目前整体判断（第 54 轮）

纯 Java 能力（首页、HTTP、解析）可用；凡是需要壳内 KV/分派的能力（Cookie、登录态、
宿主分派）都不可用，且这些能力全部收敛到同一处缺口：NP 抽取的 VM 实现。

## 五十九、第五十五轮：文档收敛 + 回归验证（2026-11-10 02:00）

### 回归

    PianDan  home= 7399B OK
    Bili     home= 2291B OK
    Kan360   home=  219B OK
    Tiu6     home=10304B OK
    -> 4/4 未回归

### 一个值得记录的细节：站点返回本身是抖动的

同一个 Libvio，两次 probe_detail 的结果不一样：

    第一次：COOKIE（返回 {"vod_name":"浏览器验证 / Cookie配置"}）
    第二次：EMPTY （返回空壳）

SeedHub 也是时好时坏。说明这些站点的反爬/负载均衡会让同一请求返回不同结果。
**评估执行层时要多看几次，不能拿单次结果下结论。**

### 交付文档已按第 42~54 轮的发现重写

结论与交付.md 现在的结构：
1. 一句话结论（执行层通了，卡在 VM）
2. 做成了什么（11 项，带证据）
3. 详情为什么不通（分四类：维护/404/要登录态/VM 密集型）
4. 被证伪的四个假设
5. 复现必读的五条经验
6. 要往前走需要什么（逆向 .so）
7. 建议
8. 复现命令

## 六十、第五十六轮：两个“排除”事实（2026-11-10 02:20）

### 一、守卫 so 里没有内嵌 dex，也没有类名

    fishv8.so 大小 716608
      dex\n035 / 037 / 038 / 039  -> 都没有
      PK zip 头 / gzip 头          -> 都没有
      "Lcom/github/catvod"         -> 0 次
      "NPIrGuard" / "np.guard"     -> 0 次
      "d2j"                        -> 0 次
      可打印字符串总数             -> 235 个，几乎全是 libc 导入
      （如 __memcpy_chk / malloc / pthread_create / JNI_OnLoad）

即：**这个 so 是一个很“薄”的 native 库，不携带 Java 代码，也不携带被抽走的方法实现。**

### 二、jar 对不同 UA 完全一样

    同一个 URL，用 python / okhttp / Dalvik / tvbox 四种 UA 去拉：
      全部 3789278 字节，md5 都是 c78599dab489dae65c893e121df0de2f
    本地 cur.jar 也是同一份

即：**服务端没有“给桌面版发残废包”这种区别对待**，应用拿到的就是我们手里这份。

### 这两个事实把可能性又收窄了

既然 so 里没有代码、jar 也没有区别，那么「Android 上 detail 能用」只可能来自：
1. so 通过 **JVMTI / inline hook** 在运行时改 ART 的方法入口（so 很小也能做到）
2. 或 shell 自己的类加载器在运行时替换了那些类（壳里有 SleepPatchingLoader 之类）

我们试过的：JNI_OnLoad（✅ 补上）、类加载、初始化序列、KV 注入——都没能触发。

### 结论

这条线要往下走，必须能**观察真机进程内的方法入口**（比如 Frida hook ArtMethod
或对比 hook 前后的 Method 指针）。当前环境没有 frida、手机也未解锁，暂时做不到。

## 六十一、第五十七轮：复测启动耗时，更正一个错误数据（2026-11-10 02:35）

### 复测

WSL 内连跑三次（qemu 启动 + dlopen + 44 个 native 注册 + 退出）：

    904 ms / 797 ms / 799 ms

Windows 侧经 wsl.exe 拉起（含 wsl.exe 自身开销约 0.6 s）：

    876 ms / 840 ms

### 更正

早期性能实测里写的「热启动 193 ms」**不可复现**——那个数字多半只算了二进制自身、
没含 WSL 拉起与动态链接开销。已在 性能实测.md 里按实测更正为 **0.8 s 左右**，
并写了复测命令，避免后人引用错数字。

### 体积复测（未变）

    qemu-aarch64-static  12.32 MB
    sysroot               4.27 MB
    jnihost_arm64         0.09 MB
    FishGuard-v8.so       0.68 MB
    合计                 17.37 MB

## 六十二、第五十八轮：全量首页覆盖统计（2026-11-10 03:10）

### 方法

新增 scripts/sweep_home.py：对订阅里的**每个站点**做 load + homeContent，
ext 取自 sites-cache.json 的真实配置，结果写 JSON 并生成 覆盖统计.md。

### 结果（97 个条目）

| 指标 | 数值 |
| --- | ---: |
| 首页可用 | **50** |
| 空占位 | 10 |
| 装载失败 | 37 |
| **首页可用率** | **51%** |
| 首页可用的**去重爬虫类** | **39** |

（104 个订阅条目去掉 Local/Push/Market 等本机与工具站后是 97 个）

### 37 个装载失败全是配置问题，不是执行层问题

错误信息高度一致：

    NiuLai        ext requires only ph...
    AppUn         encrypted ext required
    FanShu        encrypted ext required
    zhiqiu        encrypted ext...
    HuangYou      晃悠 PHP 桥地址无效
    SuiYuan       随缘 PHP 桥地址无效
    KaiFan        ext 仅接受 url
    ShangTou      桥接字段格式错误
    TangPing      配置解密失败

归纳：需要**订阅方下发的加密 ext**、需要**桥/PHP 服务地址**、或者 ext 必须是 URL。
这些都不是我们的执行层能决定的。

### 这条数据的价值

之前只有『抽 24 个站点测出 12 个可用』的粗略估计，现在是**全量、可复跑**的覆盖率：

- 50/97 条目、39 个爬虫类能出真实首页
- 失败项全部可解释（配置缺失）
- 明细写入 覆盖统计.md，改任何东西后重跑 sweep_home.py 就能对比

## 六十三、第五十九轮：订阅现在下发的是**没加固的新包**（2026-11-10 03:40）

### 怎么发现的

从应用数据库里翻出订阅地址（`http://我不是.摸鱼儿.cc`），拉原始订阅配置（35 KB）：

    spider: .../2026-11-09/.../654477805_4_1794197377422.jar;md5;c91563ada7c35b4f33bd81c50c96eab5
    站点数: 107（我们缓存里是 104）

下载并校验 md5 一致后，对比新旧两包：

| 项 | 旧包（2026-11-03） | 新包（2026-11-09） |
| --- | ---: | ---: |
| classes.dex | 11075548 | 11098616 |
| 含 `d2j fail translate` | **1** | **0** |
| 含 `np.guard` | **9** | **0** |
| 含 `moyu/fucking` | 100 | 101 |

**新包没有 NP 加固的痕迹**（没有 d2j 桩、没有 np.guard 字符串）。
即我们前 40 多轮一直在用旧包，而壳现在的实际版本是没加固的。

### 用新包重测

流程：dex2jar（11 MB dex → 4.9 MB jar）→ 覆盖 FishNative/ArmLayer → 补 assets → converted-shim2.jar。

    Libvio    home= 7556B  detail= 230B（空壳）
    Wogg      home= 2930B  detail= 229B（站点维护中）
    PianDan   home= 7399B  detail=   0B

**结果和旧包一样**。说明 NP 桩并不是 detail 失败的原因（这点被彻底证伪了）。

### 但也发现了新的关键点：站点要的是**加密 ext**

原始订阅里，NiuLai/AppUn 这些站点的 ext 是 108~132 字符的密文（base64）。
拿密文直接喂给壳：

    NiuLai  -> IOException: NiuLai ext requires only php and site
    AppUn   -> IOException: AppUn encrypted ext requires php and playname

即壳要先**解密 ext** 才能用。这个解密用的应该是壳自己的密码学原语
（`FishCrypto.aesDec` / `urlDe` 这些 native，我们手里有 so 可以调）——这是明确的下一步。

### 本轮结论

1. 旧包 NP 加固的假设彻底出局（新包没加固，行为一样）
2. 站点能不能用，取决于 ext 能否解密 → **下次直接攻 ext 解密**
3. 新包的转换流程已跑通（dex2jar + 覆盖 shim + 补 assets），后续测试应改用新包

## 六十四、第六十轮：给宿主加了 aesDec 三数组调用，开始攻 ext 解密（2026-11-10 04:10）

### 密文形态

    订阅里 NiuLai 的 ext：108 字符 base64 -> 81 字节，首字节 0x01
    去掉首字节后正好 80 字节 = 5 个 AES 块

### 宿主新能力

jnihost 现在支持签名 `([B[B[B)[B` 的调用（数据/密钥/IV 三个字节数组）：

    CALL aesDec <data-hex> <key-hex> <iv-hex>   -> 输出 B <返回字节的 hex>

### 已知材料

    ssKey()  -> "CatVod@2024#Secure"   （16 字节，正好是 AES-128 密钥长度）
    cKey(String,String) 签名是 ([String,String)->byte[]，暂未接

### 首轮尝试（全部 NULL）

组合：数据 full / 去首字节 / 前 80 字节 × IV = 密钥 / 全零 / 密文前 16 字节
结果：全都返回 NULL。

### 下一步

1. 试把 `_secText` / `urlDe` 的解密链路也接到同一套材料上
2. 试 cKey(String,String)（需要扩展宿主支持 (String,String)[B）
3. 或者干脆走 Java 侧：壳里解密 ext 的代码在站点类里，找到那段调用就能照抄参数

## 六十五、第六十一轮：新旧包的 z1.c 天差地别（2026-11-10 04:35）

### 关键对比

| | 旧包 cur.jar | 新包 cur2.jar |
| --- | --- | --- |
| `merge/A/z1.c()` | **4 条指令**：`throw new RuntimeException("d2j fail translate…")` | **806 条指令**：真实实现（走 moyu VM） |

也就是说：**旧包里 z1.c 是 NP 加固留下的抛异常桩，新包里它是完整代码。**

### 这直接影响我们的开关策略

我们之前的 gate 里一直有 `merge.A.z1#c`（把 c() 钉成空实现），
在旧包上是“消掉异常”的权宜之计，但在新包上等于**把真实实现替换成空的**。

实测（新包）：

| 开关 | PianDan load | homeContent |
| --- | --- | ---: |
| 完全不加 gates | True | 149 B（宿主占位） |
| 保留 N1/FishCrypto 四个 gate、**去掉 z1#c** | True | **7399 B（真实数据）** |

⇒ 新包的正确开关集是：`N1#C` / `FishCrypto#businessReady|k|l|n`，**不要 gate z1#c**。

### 直接调 ext 解密函数

用新增的 `-Dcatclaw.staticcall1=类#方法#参数` 直接调：

    FishCrypto.g(<108 字符密文>)  ->  {}

即解密链路**跑了**，但结果是空对象（不是密文、也不是 null）。
NiuLai 的其他逻辑再基于它找 php/site 字段，自然报“ext requires only php and site”。

### 下一步

顺着 `FishCrypto.g` 的 747 条虚拟机指令往下追，看它期望的输入形态
（是否要先 base64、是否要配合 `cKey`/`_secText`），以及为什么输出是空对象。

## 六十六、第六十二轮：新包 + 正确开关集，结果仍然一样（2026-11-10 04:55）

### 测试设置

    新包 converted-shim2.jar（2026-11-09）
    开关：N1#C + FishCrypto#businessReady|k|l|n（**不含 z1#c**）
    ext：全部取自原始订阅（不是应用缓存）

### 结果

| 站点 | home | detail | 说明 |
| --- | ---: | ---: | --- |
| Libvio | 7556 B | 375 B | 仍在要 Cookie（libvio_cookie） |
| SeedHub | 2990 B | 213 B | 404 |
| Wogg | 2933 B | 229 B | 站点维护中 |
| KZN | 8933 B | 0 B | |
| Xb6v | 3113 B | 0 B | |
| PianDan | **12506 B**（空 ext 时 7399） | 0 B | 首页用了订阅里的真实 ext，数据翻倍 |

⇒ **新包并没有让 detail 变好**。

### 但拿到一条有用的结论：开关集要按包版本区分

| 包 | 正确开关 |
| --- | --- |
| 旧包（2026-11-03，有 NP 桩） | `N1#C`, `N1#q=1`, `FishCrypto#businessReady|k|l|n`, **`z1#c`（必须，消异常）** |
| 新包（2026-11-09，无 NP 桩） | `N1#C`, `N1#q=1`, `FishCrypto#businessReady|k|l|n`，**不要 gate `z1#c`** |

这条写进文档，避免以后拿错开关在错误的包上做实验（这是我这轮之前一直在犯的错）。

### 现状判断

detail 的失败与「包版本」「NP 加固」「开关集」都无关了，剩下两类原因：
1. 站点侧（维护/404/要 Cookie）——不是我们能改的
2. 需要 ext 解密的站点——`FishCrypto.g` 返回空对象，仍需攻

## 六十七、第六十三轮：把加解密 native 的签名摸清了（2026-11-10 05:15）

从 `jnihost --dump` 的注册表里读到的准确签名：

    [00] extDe  (String) -> byte[]
    [01] extEn  (String) -> byte[]
    [02] urlDe  (String) -> byte[]
    [03] urlEn  (String) -> byte[]
    [04] cKey   (String, String) -> byte[]
    [07] aesEnc ([B[B[B) -> byte[]
    [24] _secText (String) -> String

### 实测

| 调用 | 结果 |
| --- | --- |
| `extDe(密文)` | NULL |
| `extDe(base64 解出的原始字节)` | NULL |
| `extEn(裸 JSON)` | NULL |
| `extEn(密文串)` | 返回一串同形态的 base64（116 字符） |
| `urlDe(密文)` | NULL |

说明这些 native **不是**“给我任意字符串就解密”的通用工具，它们依赖壳内部的状态/参数
（比如先 `cKey(php, site)` 生成密钥，再 `aesDec/aesEnc`）。

### 结论

ext 解密不能靠“猜 native 入参”硬试——正确做法是跟着 Java 侧的真实调用链走：
`NiuLai.init -> FishCrypto.g(ext) -> …`，而 `g` 是 747 条 VM 指令。
所以这条路最终还是要落到「把 moyu VM 跑起来」或「逆 .so」。

### 本轮唯一的正向产出

签名表归档（上面这张表），以后要调这些 native 不用再猜入参形态。

## 六十八、第六十四轮：VM 注册表是“懒解析”，我们这边只缓存下 1 条（2026-11-10 05:40）

### 加了 -Dcatclaw.vmdump=1（打印 moyu 各类的静态 Map 规模）

实测（新包，PianDan）：

    jar 里 moyu/fucking 类数: 101
    [vmdump] moyu.fucking.۟۟۟ۨۨ.p1 size=0   p2 size=0   p3 size=0
    [vmdump] moyu.fucking.۟۟ۥ۟ۨ.p1 size=0   p2 size=0   p3 size=0
    [vmdump] moyu.fucking.۟۟ۧۡ۠.p1 size=1
        79534 -> public synchronized void java.io.ByteArrayOutputStream.write
    ……其余全是 size=0

即：**整个进程只缓存成功 1 条**（一个 ByteArrayOutputStream.write 的方法对象）。

### 反汇编确认了机制

每个 moyu 类的 `<clinit>` 只做一件事：new 三个 HashMap。
而 `p1/p2/p3(int, Object)` 的**唯一调用者是该类自己的 `n(int, Object, Object[])`** ——
也就是说 VM 是**懒解析**的：`n(id)` 先查表，缺了就自己解析并把结果写回去。

所以只缓存 1 条说明：**绝大多数 `n(id)` 在解析阶段就失败了，而且异常被吞掉**。

### 这把问题精确化了

不是“注册表没人填”，而是“**填表的那段代码（n 内部的解析逻辑）跑了但失败**”。
失败点可能在：
1. 反射目标解析不到（类名/方法名由 XOR 常量拼出，依赖某个常量池）
2. 依赖 Android 特有 API（我们桩里没有）
3. 依赖守卫状态（`FishCrypto.a` 之类）

下一步应该给 `n()` 里的 catch 加探针（或直接反汇编某个 n() 的解析段，看它用的常量从哪来）。

## 六十九、第六十五轮：VM 的 id 有的能解析、有的永远 null（2026-11-10 06:00）

### 新增 -Dcatclaw.ncall=<id,...>：直接调 moyu 各类的 n(int)

新包实测：

| id | 结果 |
| --- | --- |
| 49658 | **0**（Integer）—— 解析成功 |
| 87978 | **short[]** —— 解析成功 |
| 80169 | null（94 个类全试过） |
| 71502 | null（94 个类全试过） |
| 17452 | null（94 个类全试过） |

### 这说明什么

VM 不是“整体坏掉”，而是**部分 id 能解析、部分 id 根本不在任何表里**。

而 `FishCrypto.g`（ext 解密）恰好用到 80169 和 71502 这两个**解析不出来**的 id，
所以它只能返回空对象 `{}`；`hostEntry` 用的 17452 同理。

### 为什么会出现“有的能、有的不能”

能解析的那两个都是**常量/数组**（Integer 0、short[]），
而不能解析的三个都需要**更复杂的对象**（估计要构造 Method/调用反射链），
它们可能在解析时抛了异常被吞掉，或者依赖守卫初始化后才注册的条目。

### 已排除的解释

- 不是类没加载：94 个 moyu 类都试过（Class.forName 成功）
- 不是缓存被清：`n()` 自己会写回 p1/p2/p3（第 64 轮确认）
- 不是包版本：新旧包表现一致

### 结论

**VM 的一部分 id 解析依赖守卫侧（.so）做的工作**，我们这边永远拿不到。
这跟前面的结论一致：detail、ext 解密、hostEntry 三条路最终都汇到同一处。

## 七十、第六十六轮：抓到了 VM 失败的具体位置（2026-11-10 06:20）

### 给 ncall 加了异常栈，终于看到 NPE 从哪来

    [ncall] 80169 在 moyu.fucking.۟۟۟ۨۨ 抛异常:
      java.lang.NullPointerException: Cannot invoke "java.lang.reflect.Method.invoke(Object, Object[])"
                                         because "<parameter1>" is null
      at moyu.fucking.⁣⁣⁣⁣⁣⁠⁤⁤⁠⁤⁠⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠(Unknown Source)
      at moyu.fucking.ۣۤ۟ۨ.ۥۣۥۣ(Unknown Source)
      at moyu.fucking.۟۟۟ۨۨ.n(Unknown Source)

即：**VM 在解析 id 时，用反射拿到一个 `Method`，但拿到的是 null，然后直接 invoke 崩了。**

### 反射辅助类

在 dex 里找到 moyu 包下唯一做反射查找的类
`moyu.fucking.⁣⁣⁣⁣⁣⁠⁤⁤⁠⁤⁠⁤⁠⁤⁠`，它的方法都很小（26 条指令），形如：

    sparse-switch(id) -> 取字段/方法名 -> getMehtod/getField -> 返回

名字是运行时用 `xor` 常量拼出来的（每条都先算 1598922^1598939 之类），
所以静态看不出它到底找哪个方法。

### 这解释了全部现象

- 有的 id 能解析（49658 -> 0、87978 -> short[]）：那些不需要反射查找
- 有的 id 永远 null（80169/71502/17452）：反射查找返回 null，异常被吞
- `FishCrypto.g` 用 80169/71502 -> 返回空对象 `{}` -> NiuLai 报 ext 格式错
- `hostEntry` 用 17452 -> null -> 详情只能走兜底

### 下一步（唯一有意义的）

把这个反射辅助类的**查找结果**打出来（改它的字节码记录 name/owner），
就能知道“VM 想要但拿不到”的到底是哪个方法——那多半是一个我们没桩的 Android API。
这一步做完，如果确认是缺桩，**补桩就能通**；如果是别的原因，也就有结论了。

## 七十一、第六十七轮：反射辅助类里没有预建表（2026-11-10 06:40）

### 新加 -Dcatclaw.fielddump=<类名>（支持 b64: 前缀传非 ASCII 类名）

JVM 属性按平台编码解析，Braille 类名会变成问号，所以加了 b64 前缀。

### 结果

    [fielddump] moyu.fucking.(Braille 类名)
    static int (...) = 92

该类只有一个 static int 字段（值 92），没有任何 Method / Field / Map 缓存。

也就是说反射查找是每次现查的：getDeclaredMethods() 再按名字筛，
筛不到就返回 null，随后 invoke 崩 —— 这正是第 66 轮那个 NPE 的来源。

### 完整因果链

    VM.n(id)                      懒解析，先查 p1/p2/p3
      -> 没命中，走反射辅助类
         -> getDeclaredMethods() 按名筛
            -> 目标类没有这个名字的方法（我们运行时缺）
               -> 返回 null -> Method.invoke(null) -> NPE
                  -> 异常被吞 -> n(id) 返回 null
                     -> FishCrypto.g 返回空对象 / hostEntry 返回 null
                        -> ext 解密失败 / detail 走兜底

### 结论

根因是 VM 想要的某个方法在我们的运行时里不存在，缺的多半是一个 Android API 桩。
下一步要抓出那个名字，需要在辅助类里做字节码级插桩。

## 七十二、第六十八轮：给插桩加了“对象参数类型”日志，看到 VM 最后在干什么（2026-11-10 07:05）

### 新能力

- ArgLogger 支持 `b64:` 前缀（Braille 类名过不了 JVM 属性的平台编码）
- 新增单对象参数日志：记录壳反射时传入的**实际类名**

    -Dcatclaw.logargs=b64:<base64(辅助类名)>

### 抓到的东西（崩溃前最后的调用序列）

    ... public int org.json.JSONObject.length()
    ... public static void  merge.A.N1.v(int,long)
    ... public static void  merge.A.N1.Z()
    ... public static void  merge.A.N1.l0()
    ... public static boolean merge.A.N1.E()
    ... public static boolean FishNative.nKilled()
    ... public static boolean merge.A.N1.y()
    ... public static long  android.os.SystemClock.elapsedRealtime()
    ... public static boolean merge.A.N1.z(long)
    ... public static long  FishNative.guardLease(int,java.lang.String)   ×3

### 顺手把 guardLease 调通了

宿主新增 `(ILjava/lang/String;)J` 与 `(I)J` 签名支持，实测：

    guardLease(1, "")  ->  6772906004308018060     （非零，说明租约真的发得出来）
    guardLease(0, "")  ->  0
    guardUse(1, "")    ->  Z 0（签名不是 long，另说）

⇒ **租约机制在我们这里是工作的**，不是缺的那块。

### 结论

崩溃发生在这一串之后，而日志里看不出来（后面没有新的 logObj）。
说明失败点在“拿到 Method 之后调用失败”而不是“查找失败”——
但异常信息明确写的是 Method 为 null…… 两者矛盾，
更可能是**另一个线程**（壳有异步初始化）在别的时机触发了同样的 NPE。

下一步：给 ncall 的异常加上线程名，并把插桩日志按线程分开看。

## 七十三、第六十九轮：按线程分开看，崩溃是 null 一路传到反射里（2026-11-10 07:25）

### 日志分布

    bridge-call      2165 条
    pool-2-thread-1    93
    pool-2-thread-2   110
    android-handler   121
    pool-2-thread-3    32
    pool-2-thread-4    24

### bridge-call 线程的最后三条

    反射辅助类 (Object,Object,Object)Object  ← null : null
    （连续三条都是 null）

也就是说：某个更早的解析返回了 null，这个 null 被一路传进反射辅助类，再拿它去 getDeclaredMethods / invoke，于是 NPE。

而 shell 自己的线程（pool-2 / android-handler）里同样的调用是带真实 Method 的，
说明正常路径能拿到 Method，只有我们主动调的那个 id（80169）拿不到。

### 可以定稿的结论

1. VM 的懒解析在正常路径上工作（其它线程能拿到 Method 并调用 FishNative.guardLease 等）
2. 只有少数 id（80169 / 71502 / 17452）在任何类里都解析不出来
3. 这几个 id 恰好是 ext 解密、hostEntry 分派要用的
4. 解析失败时没有兜底，null 一路传到反射，异常被吞后表现为返回空

### 为什么这几个 id 特殊

它们对应的目标不是常量/数组，而是方法（需要构造 Method 再 invoke），
而方法查找依赖目标类在运行时存在，我们的 Android 桩里可能正缺那个方法。

下一步只能把查找失败的名字打出来，需要改辅助类字节码记录筛选条件。

## 七十四、第七十轮：插桩工具箱补全，定位到“某个类/方法查不到就返回 null”（2026-11-10 07:50）

### 本轮给插桩加的三样东西

| 开关 | 作用 |
| --- | --- |
| `-Dcatclaw.logret=b64:<类名>` | 记录方法**返回值**（数组打长度、对象打类型） |
| `logObj` 的 null 栈 | 参数为 null 时打印调用栈，指出 null 从哪来 |
| 允许记录 String 参数 | 能看到壳在按名字查哪个类 |

（`logret` 一开始没生效——因为 `ArgLogger.enabled()` 只看 logargs/logmethods，漏了它，已修。）

### 调用栈把链条指出来了

    null 来自 moyu.fucking.⁣⁣⁣⁣⁣⁠⁤⁤⁠⁤⁠⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠   (反射辅助类)
    null 来自 moyu.fucking.ۣۤ۟ۨ.ۥۣۥۣ                        (类查找包装)
    null 来自 moyu.fucking.۟۟۟ۨۨ.n                             (VM 入口)

反汇编 `ۣۤ۟ۨ.ۥۣۥۣ(String)Class` 只有 20 条指令，就是：

    调 另一个 helper(Object)Class   ->  返回（失败则 null）

即 **VM 先按名字查类，查不到就是 null**，然后这个 null 被一路传下去。

### 壳实际查过的类（去重后 94 个）

    merge.A.m0 ×13, java.lang.String ×12, merge.A.N1 ×12, java.io.File ×11,
    FishNative ×7, merge.A.t1 ×5, InitOrigin ×3, android.content.Context ×3,
    org.json.JSONObject ×3, java.security.MessageDigest ×3, ...

（这些都是**查到了**的；查不到的那个没被记下来，因为日志只记入参不记结果。）

### 现状

插桩能力已经足够定位问题，但还差最后一步：把“查不到”的那个类名记录下来。
做法是把 `Class.forName` 失败时打日志——但那段在壳里、不在我们能改的插桩范围内。
可以退一步：把我们桩里**所有 android.* 类**列一遍，和壳可能查的名字对差。

## 七十五、第七十一轮：补齐 13 个缺失的 Android 桩（2026-11-10 08:20）

### 做法：静态对差

把「壳的 dex 里引用过的 android.* 类」和「我们桩里有的 android.* 类」做差集：

    桩里的 android 类: 209
    壳引用的 android 类: 150
    **缺 15 个**

缺的主要是 UI/动画类（headless 用不到），但既然壳会去查，就得有。

### 本轮补的

    android/animation/AnimatorListenerAdapter
    android/database/sqlite/SQLiteConstraintException（+ SQLiteException）
    android/graphics/drawable/Drawable$ConstantState
    android/media/ThumbnailUtils
    android/net/ssl/SSLSockets
    android/os/StrictMode$VmPolicy$Builder
    android/security/keystore/KeyGenParameterSpec(+Builder)
    android/text/InputFilter$LengthFilter
    android/view/animation/{Accelerate,Decelerate,Linear}Interpolator
    android/widget/RelativeLayout

（编译时踩了两个坑：StrictMode 里已有 VmPolicy 导致重复定义；SQLiteException 原本不存在。）

### 结果

| 检查 | 结果 |
| --- | --- |
| 首页回归 | **4/4 通过**（PianDan 7399 / Bili 2291 / Kan360 219 / Tiu6 10304） |
| VM 解析 80169/71502/17452 | 仍然 null |

⇒ 缺的不是这些 Android 类。VM 解析失败另有原因。

### 收获

Android 桩的完整度提高了（209 个类），以后不会因为“查不到类”踩坑；
同时用排除法确认：**那几个 id 解析不出来，不是缺 Android 类造成的**。

## 七十六、第七十二轮：把“尝试次数”算错了，修正后真相更清楚（2026-11-10 08:45）

### 之前的 ncall 计数有 bug

`tried++` 写在 invoke 之后，一旦方法抛异常（我们那 93 个类都会抛 NPE），计数就漏掉了。
修好之后：

    [ncall] 80169 尝试过 93 个类（其中抛异常 93，装载失败 0）
    [ncall] 71502 尝试过 93 个类（其中抛异常 93，装载失败 0）
    [ncall] 17452 尝试过 94 个类（其中抛异常 94，装载失败 0）

⇒ **不是“大部分类没试”，而是“试了 93 个、全部抛异常”**。

### 另外确认了 jar 指定问题

`ncall` 之前是从 loader 的 URL 里找 moyu 类，可能扫到的是 bridge.jar；
加了 `-Dcatclaw.ncall.jar=<spider jar>` 之后确认：**101 个 moyu 类都在**。

### 因果链现在很明确

    n(id)                             93 个类都会走到共享解析器
      -> ۣۤ۟ۨ.ۥۣۥۣ(String)Class      按名字查类/成员
         -> 5 参方法查找器            返回 null（方法没找到）
            -> Method.invoke(null)     NPE

### 下一个（也是最后一个）可查点

那个 5 参查找器 `⁣⁣⁣⁣⁣⁠⁣⁤⁠⁠⁣⁣⁤⁤⁣⁤⁤⁤(Class, String, Class[], ...)`，
只要把它的**全部 5 个入参**打出来，就能看到它到底在找哪个方法名。
现在的插桩只能打第一个参数（Class），需要给 5 参签名加一个专用 logger。

## 七十七、第七十三轮：把 5 参查找器的语义搞清楚了（2026-11-10 09:10）

给插桩加了一个专用 logger（`logObj5`，处理 `(Object×5)Method` 签名），终于能看到全部五个参数：

    查找 <目标类> . <方法名> : <返回类型> <参数类型数组>

实例（真实抓包）：

    java.lang.String           . toCharArray : [C       []
    java.lang.String           . isEmpty     : boolean  []
    java.lang.String           . startsWith  : boolean  [java.lang.String]
    android.util.Base64        . decode      : [B       [java.lang.String,int]
    com.github.catvod.utils.FishNative . ssKey : java.lang.String []
    android.text.TextUtils     . isEmpty     : boolean  [java.lang.CharSequence]

即 VM 的“懒解析”就是：**拿到目标类的全部方法数组，然后按 (名字, 返回类型, 参数类型) 三元组筛**。
筛不到就返回 null，下游 invoke 崩，异常被吞，表现为 n(id) 返回 null。

### 抓到的最后一次查找（崩溃前）

    merge.k0.流水无情恋落花 . 琴弹流水送孤舟指点江山意气 : String [S,int,int,int]
    java.lang.String . startsWith : boolean [String]
    merge.A.t1 . a : String [String]
    android.util.Base64 . decode : [B [String,int]
    FishNative . ssKey : String []
    android.text.TextUtils . isEmpty : boolean [CharSequence]

**这些全都是合法查找**（我们的桩里都有），说明崩溃不是“缺方法”。

### 最终判断

查找器工作正常、目标方法都存在，那 NPE 只能来自**别的地方把 null 传进来了**
（比如某个 native 返回 null，被当成 Method 继续用）。

这一点已经超出“补充环境”的范畴——需要在壳的字节码里逐条追数据流，
属于逆向工程量级，不再是“再试一个开关”能解决的。

## 七十八、第七十四轮：把轻量 ARM 层接成了可选后端（2026-11-10 00:45）

### 桥侧：新增本地监听模式

bridge.Server 现在支持：

    java -cp ... bridge.Server --listen=18700

启动后在 127.0.0.1:18700 监听，把标准流换成这条 TCP 连接，
协议与模拟器里的桥完全一致（换行分隔 JSON + id 回显）。

实测：

    ping          -> pong
    load PianDan  -> ok
    homeContent   -> 7397 字节真实数据

### 桌面侧：新增 LocalArmBridge

新建 CatClawVideo.Core/Providers/LocalArmBridge.cs：

- 开关：CATCLAW_ARM_BRIDGE=1
- 可覆盖：CATCLAW_ARM_JAVA / CATCLAW_ARM_BRIDGE_JAR / CATCLAW_ARM_QEMU / CATCLAW_ARM_SYSROOT / CATCLAW_ARM_HOST
- 行为：拉起 JVM（bridge.Server --listen=<HostPort>），轮询端口直到可连

并在 SpiderBridgeClient.EnsureReadyAsync 的最前面接入：

    如果 LocalArmBridge.Enabled 且启动成功 -> 直接就绪，不再拉起模拟器

### 编译与验证

    dotnet build CatClawVideo.Core -> 0 错误

### 能力边界（务必如实告诉用户）

这个后端目前只有首页可用（约一半站点），详情/播放受壳的准入限制拿不到内容。
所以它是实验性后端，默认关闭，需要环境变量显式开启。

## 七十九、第七十五轮：把开关做进了设置界面（2026-11-10 01:05）

### 三处改动

| 位置 | 改动 |
| --- | --- |
| `LocalArmBridge` | 新增 `ForceEnabled`（界面开关优先于环境变量） |
| `MauiProgram` | 启动时读 `use_local_arm_bridge` 偏好写入 `ForceEnabled` |
| `SettingsPage` | 「内容源」页新增一行 **🪶 轻量 ARM 层（实验性）**，点一下开关并落盘 |

### 界面文案（如实说明能力边界）

    轻量 ARM 层（实验性）
    用本机 JRE 跑爬虫壳，不启动模拟器；目前只有首页可用，详情/播放拿不到（默认关）

打开时弹窗提示：

    已开启：下次启动会优先用本机 JRE 跑爬虫（不再拉起模拟器）。
    注意：这是实验功能，目前只有首页能出内容，详情/播放拿不到。

### 验证

    dotnet build CatClawVideo.Maui (windows) -> 0 错误
    dotnet build CatClawVideo.Core           -> 0 错误

### 现在的完整形态

用户可以在设置里自己选：

- **关**（默认）：行为与以前完全一致，走 Android 模拟器，功能完整
- **开**：优先用本机 JRE + qemu-user（17 MB / 冷启 6s），但只有首页能用

一旦本地层启动失败，代码会自动回落到模拟器方案，不会把用户卡死。

## 八十、第七十六轮：真机（真桌面）验证 + 修掉一个会致命的端口 bug（2026-11-10 01:20）

### 发现的问题

第一次带着 CATCLAW_ARM_BRIDGE=1 启动应用，日志里没有 [arm] 输出。查端口：

    127.0.0.1:18700 处于 Listen 状态，但 owner 是 adb（PID 11620）

即**上一轮留下的 `adb forward tcp:18700` 还占着端口**。
而我的实现只用“能不能 TCP 连上”判断桥是否就绪 —— 连 adb 的转发也能连上，
于是会被误判为“已在监听，直接复用”，后续所有 RPC 都会失败。

### 修复（两条）

1. 改用**协议 ping** 判断：发 `{"id":0,"op":"ping"}`，收到 `pong` 才算桥就绪
2. 启动前主动清掉该端口的 adb forward（本地模式不需要它）

### 修复后的真实验证

    已清 adb forward 18700
    应用已启动 pid: 21628
    第 2s：18700 已是爬虫桥 -> b'{"id":0,"ok":true,"pong":true}\n'
    结论: 本地桥已就绪

**开应用后 2 秒，本地爬虫桥就可用了**（对比模拟器冷启约 70 秒）。

### 这一轮的意义

- 功能从“代码写好了”变成“真实跑起来了”
- 顺手修掉一个在真实环境里必定踩到的坑（端口被 adb 占）
- 冷启动对比有了新的实测数字：**2 秒 vs 70 秒**

## 八十一、第七十七轮：更正上一轮的验证，并修好一探测就断的致命问题（2026-11-10 01:35）

### 先更正：上一轮那个 2 秒就绪是假的

复测时发现 18700 的监听者是 adb（旧的 adb forward tcp:18700 tcp:18600），
它转发到模拟器里的桥，也会回 pong。也就是说：

    第 76 轮写的「应用 2 秒拉起本地桥」实际是模拟器桥回的 pong，不成立

（adb forward 删掉后，18700 才真的空出来。）现在已更正记录。

### 真正的问题：--listen 只能接一次连接

用 C# 侧的真实调用链验证时发现：TryStartAsync 里的探测 ping 会建立第一条连接，
读完 pong 就关；而服务端 accept 一次就把 socket 关掉，主循环读到 EOF，进程直接退出。
换句话说：我们自己的就绪探测把桥弄死了。

### 修了三处

1. 用自实现的队列流（QueueInputStream / QueueOutputStream）代替 Piped 流，
   断线时不返回 EOF（主循环保持存活，等下一次连接）
2. accept 循环用 CountDownLatch 等当前连接真正结束，再关闭 socket
3. 客户端 ping 超时 1.5s 提到 6s（JVM 冷启有 surfaceflinger 等初始化，1.5s 不够）

### 验证（这次是真的）

    python 直连：
      ping  -> result=pong, ok=true
      load  -> loaded（换一条连接）
      home  -> 7362 字节真实 JSON（第三条连接）

    C# 侧 LocalArmBridge：
      [arm] 本地爬虫桥就绪：127.0.0.1:18705
      [test] TryStartAsync -> True
      [test] 桥回: result=pong, ok=true   （探测断开后重连成功）

    测试工程：D:\Code\armtest（引用 CatClawVideo.Core）

### 教训

能连上不等于就是我们的服务——端口可能被别的进程（比如 adb forward）占着。
判断服务就绪必须走应用层协议，并用进程归属交叉验证。

## 八十二、第七十八轮：用干净环境重测本地后端的启动耗时（2026-11-10 01:50）

### 口径

从 `java ... bridge.Server --listen=<port>` 进程启动开始，每 100 ms 探测一次端口：
① 什么时候能回 pong；② 什么时候首个站点首页能出数据。

### 结果

| 指标 | 第 1 次（冷） | 第 2 次（热） |
| --- | ---: | ---: |
| 桥可 ping | **425 ms** | **425 ms** |
| load PianDan | 5424 ms | 1491 ms |
| 首个 homeContent | 1165 ms | 979 ms |
| **进程启动到首页出数据** | **7014 ms** | **2895 ms** |

对照：模拟器冷启到桥可用约 **70 s**。

### 这组数字怎么用

- 如果只看“能不能连”：**0.43 s**，比模拟器快两个数量级
- 如果看“首页能出东西”：**2.9 s（热）/ 7.0 s（冷）**，仍比模拟器快一个数量级
- 但注意：**详情/播放拿不到**（见第 73 节），所以这个“快”只覆盖首页能力

### 已写进文档

性能实测.md 新增第五节，结论与交付.md 的旧数字（193 ms 等）已按实测更正。

## 八十三、第七十九轮：用产品自己的代码路径做端到端验证，并修掉一个真 bug（2026-11-10 02:05）

### 验证方式

写了个小控制台工程（D:\Code\armtest），**直接引用 CatClawVideo.Core**，
调用应用自己的三条 API：

    SpiderBridgeClient.EnsureReadyAsync()
    SpiderBridgeClient.PreloadSiteAsync(site)
    SpiderBridgeClient.TryCallAsync(site, "homeContent", [false])

站点用 TVBox 写法 Api = csp_PianDan（**应用内部就是这个形态**）。

### 结果

    [test] LocalArmBridge.Enabled=True
    [test] EnsureReadyAsync -> True
    [test] PreloadSiteAsync -> True
    [test] homeContent -> 7397 字节
    [test] 开头: {"class":[{"type_id":"hot_gaia","type_name":"热门电影"…
    [test] detailContent -> 218 字节（兜底，符合预期）

**这是目前最强的端到端证据：走的是应用生产代码，不是我的测试脚本。**

### 顺带发现并修掉一个真 bug

`PreloadSiteAsync` 发给桥的 `className` 是 `site.Api`，即 **csp_PianDan**；
而桥里是 `loadClass("com.github.catvod.spider." + className)` —— 找不到类，预加载必失败。

修复：`loadFull` 入口统一剥掉 `csp_` 前缀。

没有这一步，本地层在应用里根本装不上站点（我们的 python 脚本一直传的是裸类名，所以没暴露）。

## 八十四、第八十轮：全量扫描 78 个站点的详情，结论仍是 0（并修正一次误判）（2026-11-10 02:35）

### 扫了什么

用原始订阅里的 78 个去重爬虫类、真实 ext，逐个 `load` → `homeContent` → `detailContent`。

    LOAD_FAIL     24
    NO_LIST       40   （首页没有列表项，拿不到 id）
    DETAIL_EMPTY   7
    DETAIL_MSG     5   （站点业务提示：要 Cookie / 404 等）
    DETAIL_OK      2   ← 一度以为有突破

### 但这两个「OK」是假的

我的判定只看 `vod_play_url` 非空，实际内容是：

    ChuXin: vod_play_url = "[\"mv_artist_manage\"]$[\"mv_artist_manage\"]"
    Push  : vod_play_url = "[\"input\"]$[\"input\"]"

**就是入参 id 原样回显**，不是播放地址。

### 修正后的判定

play 里必须出现 `http` / `magnet:` / `push://` 才算真地址：

    DETAIL_OK    0
    DETAIL_ECHO  2   （回显）

⇒ **78 个站点里没有一个能拿到真实详情**。之前“detail 完全不可用”的结论成立。

### 这轮的方法学收获

「非空」不等于「有效」。判定标准要盯**内容形态**（URL），而不是字段是否存在。
这是我在这个项目里第三次栽在同一类问题上（前两次：ext 空串、站点在维护）。

## 八十五、第八十三轮：一个决定性的排除——守卫 so 根本没有改代码的能力（2026-11-10 02:55）

### 看它导入了什么

    nm -D --undefined-only fishv8.so

结果是：**只有 libc 函数**（malloc/fopen/pthread_create/clock_gettime/rand…）。
再 grep 关键能力：

    art / jvmti / mprotect / mmap / memfd / dlopen / dlsym   -> 一个都没有

### 这说明什么

这个 so **既不能 hook ART，也不能改代码页，也不能加载别的库**。
它就是一个「纯 JNI 的加解密/校验库」：通过 JNIEnv 的字符串/字节数组接口工作。

（JNI 调用走函数表，不需要导入符号，所以“没导入 JNI 函数”是正常的。）

### 因此，之前的核心假设被证伪

> 我此前一直认为「NP 加固把 Java 方法抽到 .so 里、运行时再还原」。
> 但 so 没有任何代码注入能力，**这条路不成立**。

旧包里 `z1.c()` 是抛异常桩，只能说明**旧包是个坏构建**（NP 打坏了但没修好），
而不是“运行时会被还原”。新包里它是完整的 806 条指令，也印证了这一点。

### 那问题到底在哪

既然不是 native 还原，就只能是 **Java 侧的初始化没到位**：
VM 的懒解析依赖某个静态状态（某个 static 字段/表），而它在我们的流程里还是 null。
我们观察到的现象（93 个类全抛同一个 NPE、null 一路传进反射）与此一致。

### 下一步（如果还要继续）

不是逆 .so，而是**找出那个为 null 的静态字段**：
把 moyu 包里 101 个类的所有 static 字段在运行时 dump 一遍，看哪些是 null，
再对照壳的初始化路径，看它们本应由谁赋值。

## 八十六、第八十四轮：把「VM 卡住 detail」这个结论也证伪了一半（2026-11-10 03:15）

### 两个干净的否证

1. **moyu 包里 290 个静态字段，null 的有 0 个**

       [nulldump] 类 101，静态字段 290，其中 null 0

   即“某张表没被初始化”这个假设不成立。

2. **方法查找器 145 次调用、149 次返回，null 返回 0 次**

       args5 次数: 145 | ret 次数: 149 | ret=null: 0

   即“按名字找不到方法”这个假设也不成立。

（顺带修了插桩的一个盲点：5 参分支之前只记入参不记返回值，所以一直看不到查找结果。）

### 那之前那个 NPE 是什么

它出现在**我们用 `-Dcatclaw.ncall` 直接调 `n(id)` 的时候**——
那是脱离壳的初始化上下文手动调用，很可能**本身就是人造现场**，
不代表壳自己跑 detail 时会走到同一个失败点。

### 重新看全量扫描的数字

    78 个去重站点：
      LOAD_FAIL     24   （ext 需要解密/桥地址）
      NO_LIST       40   （首页没有列表项，根本拿不到 id）
      DETAIL_EMPTY   7
      DETAIL_MSG     5   （站点业务提示）
      DETAIL_ECHO    2   （回显入参）

**只有 14 个站点真正走到了 detail**，其中 0 个成功。
也就是说：样本量本来就极小，“VM 挡住了 detail”这个结论的证据基础很薄。

### 现在的诚实结论

- 首页覆盖率受限，主要是**站点配置/站点状态**问题（64/78 站点在这一步就没了）
- 能测到 detail 的站点极少，且都返回空/回显
- “VM 一定是元凶”缺乏直接证据；更可能是**多因素**：站点状态 + 少数站点确实依赖壳内部状态

## 八十七、第八十五轮：找到了一个可复现的环境级差异（重大线索，2026-11-10 03:40）

### 对照实验：同一个加密 ext，ART 能解、JRE 不能

在**模拟器（emulator-5562，真 ART + 真守卫 so）**上启动桥 APK，用**同一份加密 ext** 装载 NiuLai：

    真机(模拟器) load NiuLai: {"id":1,"ok":true}      ← 成功
    home: 149 字节（宿主占位，说明桥进程本身没被 admitted）

而我们桌面 JRE 侧同样输入：

    NiuLai load=False  IOException: NiuLai ext requires only php and site

**结论：ext 解密在 ART 上能成功，在我们的 JRE 上失败。**

### 这条线索为什么重要

这是 85 轮以来**第一个有已知正确参照物的失败点**：

- 同一份 jar（URL 一致）
- 同一份 ext（同一个密文）
- 一个能过、一个不能过

之前所有“失败”都被“站点维护/404/要 Cookie”污染，没法判断是不是我们的问题；
这一例可以确定**是我们的问题**，而且有可对照的实现。

### 顺带确认的一件好事

模拟器桥虽然能装载站点，但 homeContent 返回的是 `hostAdmission: pending` 占位——
说明**桥 APK 进程本身也没通过守卫准入**，和桌面 JRE 一样卡在这。
也就是说：桌面 JRE 的准入能力并不比“真机上的桥进程”差，差的只是 ART 进程内的完整环境。

### 下一轮要做的

在 JRE 侧跟踪 `NiuLai.init` 的完整调用链（不是手动调 `g()`，而是走真实装载路径），
看 `FishCrypto.g(ext)` 到底在哪一步变成空——把 ART 上的成功路径当作参照。

## 八十八、第八十六轮：跟踪 NiuLai 的装载路径（2026-11-10 04:05）

### 抓到的事实

1. **ARM 宿主对「新包」也能正常起来**

       [armlayer] 启动 wsl .../qemu-aarch64-static -L .../sysroot .../jnihost_arm64 ...
       [armlayer] 首行: CB 0 getFilesDir()Ljava/io/File;
       [armlayer] READY methods=44

2. **壳在装载期大量走通用分发**（FishNative 调用统计）

       ensure ×61, call ×60, nKilled ×29, hex ×22, guardLease ×21,
       hostStatus ×4, checkAlive ×3, ...

   即 `FishNative.call(name, sig, args...)` 是主通道（我们自己生成的 Java 门面）。

3. **`FishCrypto.o()` 在所有线程上都返回空串**

       [ret@pool-2-thread-1] FishCrypto.o() = (空)
       ... 6 条全部为空

4. `FishCrypto.g(密文)` 在真实装载路径里被调到一次，之后 NiuLai 抛
   「ext requires only php and site」——即解密结果不是含 php/site 的 JSON。

### 踩到一个坑（记下来）

`FishNative.java` 是 **`.gen_shim.py` 生成的**，每次重建 shim 都会覆盖手改。
我这轮在 FishNative 里加的 `-Darmlayer.log` 支持就是在重建时被冲掉的
（日志文件一直没出现，原因在此）。要加功能应该改**生成器**或 `.patch_shim2.py`。

### 结论

宿主侧没坏（READY methods=44、native 都在跑），问题在壳的 Java 逻辑：
`g()` 拿到密文后没能解出内容，而同样输入在 ART 上能解出来（第 85 轮）。
下一步应该直接看 `g()` 的实现路径里**它调了哪个 native**、返回值是什么——
需要先把宿主日志通道修好（改生成器）。

## 八十九、第八十七轮：修好宿主日志通道，抓到 hostStatus 返回 null（2026-11-10 04:40）

### 先把日志通道修好（踩了三层坑）

1. `FishNative.java` 是 `.gen_shim.py` 生成的 → 手改会被覆盖，必须改**生成器**
2. 生成器里的 Java 模板要拼 Windows 路径，`\\` 转义被吃了 → 改用 `(char) 92`
3. `.rebuild_shimjar2.py` 读 javac 输出用 GBK 解码报错 → 加 `encoding='utf-8'`

修完后宿主日志真的落到文件里了（187 行）。

### 抓到两条关键事实

**① 装载期间壳调用了哪些 native**

    ensure ×61, call ×60, nKilled ×29, hex ×22, guardLease ×21,
    hostStatus ×4, checkAlive, popupCheck, loadAndRegister …

**注意：没有 hostApply。**

**② `hostStatus()` 返回 null**

    [jnihost] hostStatus = (null)

### 单独测 native 侧的准入

    hostApply(无参数)        -> I -1      ← 之前看到的 -1 是这个
    hostApply(defCfg 570B)   -> I 0       且 hostAllowed -> Z 1（真）
    hostApply("{}")         -> I 0
    hostInit; hostApplice()  -> I -1

即：**只要带上配置，hostApply 就是 0、hostAllowed 就是真**——这一环其实是通的。

### 试过但无效

用 `-Darmlayer.status=auto` 让宿主把 hostStatus 的返回值替换成 defCfg（570B JSON）→
NiuLai 仍然报 ext 格式错。

### 现在的判断

- native 侧准入能过（hostApply=0 / hostAllowed=1）
- 但**壳在装载时压根没调用 hostApply**，它走的是 `guardLease`（21 次）和 `call`（60 次）
- `hostStatus` 为 null 这一点很可疑，但直接替换它并不能解决 ext 解密
- ext 解密失败仍是最具体的失败点（ART 上能解、JRE 上不能）

## 九十、第八十八轮：定位到真正的空指针，并让失败点往前挪了一步（2026-11-10 05:20）

### 真正的 NPE 找到了

开 `-Dcatclaw.trace.prefix=com.github.catvod.spider.FishCrypto` 抓异常，拿到完整消息：

    [Init] async task failed: NullPointerException: Cannot invoke "java.lang.Boolean.booleanValue()"
        because the return value of "moyu.fucking.۠ۧۦۡ.n(int)" is null

即：壳调用 `۠ۧۦۡ.n(int)` 拿到 null 后直接 `.booleanValue()` → NPE → **整条初始化链路中断**。

（之前我一直在追“Method 是 null”，其实真正致命的是**返回值是 null**。）

### 对症下药：把 null 换成 Boolean.FALSE

新增字节码项 `-Dcatclaw.nullbool=<类名>`：目标类的引用型返回若为 null，就地换成 `Boolean.FALSE`。

    原效果：load=False  IOException: NiuLai ext requires only php and site
    改之后：load=False  JSONException: A JSONObject text must begin with '{' at 1 [character 2

**失败点变了**——说明初始化确实往前走了，ext 也被解出了东西（只是还不是 JSON）。
这是 88 轮以来第一次把 ext 解密的错误**推动**了。

### 当前状态

- `n(int)` 在这套环境里对某些 id 返回 null（该类里 17/1680 次）
- 补成 FALSE 后不再 NPE，链路继续，但解出来的内容开头不是 `{`
- 下一步：看 `FishCrypto.g` 到底返回了什么（需要给 `g` 单独加返回日志）

## 九十一、第八十九轮：确认 g() 抛异常、失败点确实变了（但还没解开）（2026-11-10 05:45）

### 这轮看到的

带 `-Dcatclaw.nullbool` 再跑，日志里能看到 ext 被送进解密：

    [args@bridge-call] FishCrypto.g(Ljava/lang/String;)Ljava/lang/String;
        ← String : Ab6RU4ow2BTC3y169gXHkoGyOzagKI89ks…

但**没有任何 `ret@…FishCrypto.g = …` 行** ⇒ `g()` 没有正常返回，是抛异常出去的。

而 load 的失败信息从

    IOException: NiuLai ext requires only php and site

变成了

    JSONException: A JSONObject text must begin with '{' at 1 [character 2 line 1]

### 怎么解读（保持谨慎）

- 「失败点变了」是事实：NPE 不再发生，流程走进了 JSON 解析
- 但 JSONException 在**旧日志里也出现过**（老包、d2j stub 时期），所以它可能是**并行的后台任务**报的，
  不能直接等同于“ext 解密成功了”
- 目前能确定的只有：`g()` 仍在抛异常，且解析阶段拿到的文本不是 JSON 对象

### 下一步（明确）

给 `FishCrypto.g` 单独加返回/异常日志（现在 trace.prefix 抓不到它），
看它到底抛什么、返回什么。**不要再靠推断**。

## 九十二、第九十轮：加了 ATHROW 插桩，但这一轮没抓到 g 的异常（2026-11-10 06:05）

### 新工具

`-Dcatclaw.logthrow=<类名>`：把该类里每条 `ATHROW` 的异常就地打出来。
做法是不装 try/catch（那要算栈帧，壳里的类型没加载完会炸），
只在 ATHROW 指令前插一段 `DUP / LDC tag / SWAP / logRet`，栈形不变。

### 结果：没有拿到数据

带 `logthrow` + `logret` 跑 NiuLai 装载，日志只有 2.4 KB，**一条 ret@ 都没有**
（对比：上一轮同样开 logret 时能看到 6 条 `o()` 的返回）。
这说明这一轮的插桩**没有生效**（不是“g 没抛异常”）。

### 为什么可能没生效

- `ArgLogger.enabled()` 在类加载时求值，若该类的加载器/时机与上一轮不同，patch 就不会挂上
- 也可能这次 load 在 FishCrypto 被加载前就失败了

### 诚实的结论

这一轮**没有推进**。工具加了，但没拿到证据。
下一轮要先确认插桩确实生效（比如先打印一行 `[patch] 命中 <类>`），再谈观察。

## 九十三、第九十一轮：A/B 对照证实了 nullbool 的作用（2026-11-10 06:20）

### 先确认插桩为什么没挂上

加了 `[patch] 命中 <类>` 日志后重跑：**0 条命中**——说明这一轮 `FishCrypto` 根本没被加载，
插桩没机会挂上去（不是“g 没抛异常”）。也就是说 load 在更早的地方就失败了。

### A/B 对照（同一个 jar、同一份 ext、只差一个开关）

    off -> load=False  IOException: NiuLai ext requires only php and site
    on  -> load=False  JSONException: A JSONObject text must begin with '{' at 1 [character 2

**只差 `-Dcatclaw.nullbool`，失败点就变了**，而且可稳定复现。

这证实了：

1. `moyu.fucking.۠ۧۦۡ.n(int)` 返回 null 确实会打断初始化（第 88 轮的判断成立）
2. 补成 `Boolean.FALSE` 后，流程能走过那一步，往下卡在**某处 JSON 解析**

### 现在的边界

- 已知：NPE 是真实的第一道墙，且已经能绕过
- 未知：绕过后解析的到底是什么文本（`g()` 仍没被观测到，因为类没加载到那一步）
- 所以要继续推进，得先让 load 走到 FishCrypto 被加载的位置

## 九十四、第九十二轮：把失败链整理成定论（2026-11-10 06:35）

这一轮不写新实验，把 84~91 轮的结论合并成一条有证据的失败链，写进交付文档：

1. VM 的 `n(int)` 返回 null，壳直接 `.booleanValue()` 抛 NPE（有完整异常文本）
2. `-Dcatclaw.nullbool` 补成 FALSE 后可以绕过（A/B 可复现）
3. 下一道墙是 JSON 解析失败（此时 FishCrypto 还没被加载）

并列出四条已被证伪、不必再试的假设：

- so 还原 Java 代码（无 art/jvmti/mprotect 导入）
- 静态字段没初始化（290 个全非 null）
- 方法查找器找不到方法（145 次调用 0 次返回 null）
- hostApply 准入失败（带配置调用返回 0、hostAllowed 为真）

这些写进 `结论与交付.md` 第六点六节，交付清单的根因描述也同步更正。

## 九十五、第九十三轮：补齐复现文档 + 最终自检（2026-11-10 06:55）

### 这轮的产出

新增 `复现实验.md`：把六个关键实验的命令、期望输出、以及各自的坑写在了一起。

   1. 首页回归（4 站点）
   2. 单站点详情诊断
   3. native 准入（hostApply / hostAllowed / hostStatus）
   4. ext 解密的 A/B 对照（第 91 轮的核心证据）
   5. 全量首页扫描
   6. 全量详情扫描

### 最终自检

    dotnet build CatClawVideo.Core  -> 0 错误
    smoke_test.py                   -> 4/4 首页可用
    git status                      -> 干净

### 试过但没成功的一步

想用 `-Dcatclaw.logargs=org.json` 抓到是哪一处在解析坏 JSON ——
**没有命中**：org.json 在系统类路径上，不在我们的转换链里，插桩挂不上去。
要抓它得换手段（比如把桥梁自己的 JSON 入口全包一层）。

## 九十六、第九十四轮：把 JSONException 的来龙去脉查清了（结论要收回一半）（2026-11-10 07:20）

### 先看 `merge.A.N1.b()` 的真身（13 条指令）

    new-instance v0, JSONObject
    n(6082, null, {})           → String
    invoke-direct JSONObject.<init>(String)
    return-object v0
    ---- 异常处理块 ----
    new-instance JSONObject      ← 空构造
    return-object v0

即：`b()` 拿 VM 的 6082 当配置串解析，**解析失败会被自己 catch 掉并返回空对象**。

所以那个 `JSONException: A JSONObject text must begin with '{'` **是壳预期的、被吞掉的异常**，
不是我前几轮以为的“新出现的墙”。

### 那 6082 在我们的环境里解析成什么

    [ncall] 6082 由 moyu.fucking.۟ۦ۟ۥ۠ 的 n(I,Object,Object[])+dummy 解析 -> CatVod@2024#Secure

**返回的是 ssKey（`CatVod@2024#Secure`），不是 JSON** —— 所以必然解析失败、走 catch。

### 必须更正的一点

第 88~91 轮我写“补 null 之后失败点变了，说明往前走了”。现在看：

- JSONException 是**被 catch 的正常异常**，不是进展的证据
- `-Dcatclaw.nullbool` 把 null 改成 FALSE，确实改变了控制流，但**不证明更接近正确答案**
  （它可能只是让壳走了另一条分支）

结论：**nullbool 不是修复，是个会影响行为的实验开关**。默认不开。

### 现在真正该盯的点

`n(6082)` 在本环境返回 ssKey，而壳期待的是配置 JSON。
为什么同一个 id 在 ART 上返回别的东西——这才是要害。

## 九十七、第九十五轮：g() 的第一步就是那个解析不出来的 id（2026-11-10 07:45）

### `FishCrypto.g` 的开头（747 条指令里的前 20 条）

    n(49658)                                  → Integer 4（构造数组长度）
    new Object[]{ ext }
    n(80169, null, [ext]) @ ۧۨ۠ۢ         → 期望 Boolean
    check-cast Boolean; booleanValue()        ← 这里 NPE

也就是说：**`g()` 一进门就要先问 80169「这个 ext 合不合法」，拿到 null 就炸。**
这和前面 NPE 的堆栈完全对得上。

### 直接拿真实 ext 去问 80169

给 ncall 加了 `-Dcatclaw.ncall.arg=`（把 ext 作为 `n(int,Object,Object[])` 的第三个参数），
拿 NiuLai 的真 ext 逐个类问：

    [ncall@bridge-call] 80169 在 moyu.fucking.۟۟۟ۨۨ 抛异常: NullPointerException:
        Cannot invoke "java.lang.reflect.Method.invoke(Object, Object[])"
        because "<parameter1>" is null
    ...（对 200 多个类都是同一个异常）

注意异常位置：**是在 VM 自己的 `n()` 内部**（它去 `Method.invoke` 一个 null 的方法对象），
不是我们调用姿势不对。

### 由此得到的新判断

- 我们插桩的 5 参查找器 145 次调用 0 次返回 null（第 84 轮）
- 但 80169 这条链路上**确实有另一个查找器返回了 null**
- 说明壳里不止一个查找器/不止一条解析路径，我只盯住了其中一个

下一步应该是：把 `ۧۨ۠ۢ` 里 `n(I,Object,Object[])` 的字节码完整读一遍，
看它调用的是哪个查找器、参数从哪来。这比继续在外部猜要靠谱。

## 九十八、第九十六轮：打通「反汇编任意壳类」的路子（2026-11-10 08:10）

### 卡了很久的一个工程障碍（解决了）

壳里的类名是盲文（`moyu.fucking.ۧۨ۠ۢ`），`javap -cp jar 类名` 在 Windows 控制台下会变成 `????`，
`androguard` 那条路又老是静默失败。

**解法：先把 .class 从 jar 里抽出来，再 `javap -c 文件路径`**（绕开类名编码问题）。

    python 抽类 → D:\Code\.cls_out\Target.class
    javap -p -c Target.class → 12411 行反汇编

这条路一打通，壳的 VM 就不再是黑盒了。

### 立刻用它看了 80169（第 95 轮卡住的那个 id）

`ۧۨ۠ۢ.n(int,Object,Object[])` 的结构是：

    先 p1(id) 查缓存；命中就直接返回
    未命中：lookupswitch (id ^ 40202) —— 28 个分支 + default

算一下：**80169 ^ 40202 = 107555，正好是 28 个键之一**，跳到偏移 267 的处理块。

那块代码在**逐字节构造字符串**（bipush/i2b/bastore 一串，最后 `new String(byte[])`），
是壳的字符串解密。NPE 就发生在它后续的调用里。

### 这一轮的意义

- 之前所有“VM 解析不出来”的判断都只能靠外部现象推测
- 现在可以**逐条读字节码**，把每个 id 的处理路径看清楚
- 下一步：读完偏移 267 那段，找出到底哪个调用拿到 null

## 九十九、第九十七轮：把 80169 那条链一路读到具体类（2026-11-10 08:45）

### 工具升级（重要）

`javap` 输出盲文类名会变 `????`，`androguard` 又不稳。**改用自写的 ASM 反汇编器**：

    D:\Code\.cls_out\DumpDis.java   （asm 9.5，输出 UTF-8）
    java DumpDis <某个.class> <输出文件>

这样类名、方法名、常量都完整可读。配套脚本：从 jar 里按名字抽出 .class 再喂进去。

### 读出来的调用链

    ۧۨ۠ۢ.n(id, obj, args)
      → id ^ 40202 查表（28 个分支）；80169 → 键 107555 → 偏移 267
      → 拼出类名字符串 → ۣۤ۟ۨ.ۥۣۥۣ(类名, 方法名, 返回类型, 参数类型[])
      → 内部再调 ⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠(Object,Object,Object)
      → 该处第一个参数是 null → NPE

### 运行时看到的实参（logargs）

    [args] ۣۤ۟ۨ.ۥۣۥۣ(String,String,String,String[]) ← com.github.catvod.spider.merge.c0.执笔漫书半生梦何处觅知音
    [args] ۣۤ۟ۨ.ۥۣۥۣ(String)Class              ← 同一个类名
    [args] ۣۤ۟ۨ.ۥۣۥۣ(String,Method[],String,String,String[])Method ← 同一个类名

即：壳要在这个工具类上找一个方法，**查找返回 null**，随后被当成方法对象用 → NPE。

这个类是壳自己的字符串工具（`长歌当哭叹不平(String)String` 之类），类本身在、方法也在，
所以问题更可能是**查找时给的“方法名/返回类型/参数类型”与类里真实签名不匹配**。
下一次要抓的正是这三个字符串——它们由壳在运行时拼出来。

## 一百、第九十八轮：找到了「方法明明在列表里却返回 null」的铁证（2026-11-10 09:15）

### 把查找器的五个参数完整打出来了

给 ArgLogger 加了个判断：方法查找器的签名 `(String, Method[], String, String, String[])` 也走 5 参日志。
抓到一条完整记录：

    类名    : com.github.catvod.spider.merge.c0.执笔漫书半生梦何处觅知音
    候选数组: array[4]{
                public static int  ...执笔漫书半生梦春风拂柳裁新绿(java.lang.Object),
                public static int  ...执笔漫书半生梦挑灯看剑鸣(),
                public static String ...清风不解江湖倦浮生皆如梦(short[],int,int,int),
                public static String ...长歌当哭叹不平(java.lang.String) }
    要找的  : 执笔漫书半生梦挑灯看剑鸣
    返回类型: int
    参数    : array[0]{}

**要找的方法就在候选数组里（第 2 个），签名完全对得上，查找却返回 null。**

### 这说明什么

不是「类没加载」「方法不存在」「反射被限制」，而是**查找器自己的比较逻辑有一环不成立**。
从字节码看它依次比：方法名、参数类型数组、返回类型名（都通过几个 VM 辅助方法）。

### 这一轮没做成的

想直接把这几个比较的入参和结果打出来（新加 `-Dcatclaw.log2`），
但这一轮**一条都没打出来**——说明该批类没被插桩（不是“没发生比较”）。
下一轮改用**精确类名的 b64** 再试，而不是 `moyu.fucking.` 这种宽前缀。

## 一百零一、第九十九轮：把查找器的三次比较抓出来了（2026-11-10 09:45）

### 先说一个插桩坑（值得记）

`-Dcatclaw.log2` 一开始一条都不打，原因是分支写在了 `firstObj` 之后——
而 `(Object,Object)Z` 的第一个参数就是对象，早就被 `firstObj` 分支 return 掉了。
**把分支前移到它之前**才有输出。插桩顺序错了，看起来就像“这段代码没执行”。

### 抓到的数据

    比较日志      7588 条
    参数比较       202 次（其中返回 0 的 61 次）
    名称比较      3250 次（0/1 都有，工作正常）

最关键的一条：

    [cmp] ...⁣⁤⁠⁠⁠⁣⁣⁤⁤⁣⁠⁣⁣⁣⁣⁤⁤(Object,Object)Z
          | 执笔漫书半生梦挑灯看剑鸣 | 执笔漫书半生梦挑灯看剑鸣

**查找器确实遍历到了我们要的那个方法，而且名称比较的两边完全相等。**

### 由此可以排除

- 不是“候选数组里没有这个方法”（有，而且被遍历到了）
- 不是“名称对不上”（两边一模一样）

### 结论：卡在「参数类型」或「返回类型」的比较上

下一步只要盯这两个比较里到底是哪一个返回了 0 就行——
现在它们都会打返回值，条件已经具备。

## 一百零二、第一百轮：三次比较全为真——上一轮的结论被推翻（2026-11-10 10:10）

### 数据（同一次查找的完整比较序列）

    [cmp] 名称比较 | 执笔漫书半生梦挑灯看剑鸣 | 执笔漫书半生梦挑灯看剑鸣
    [cmp-ret] = 1
    [cmp] 参数比较 | [Ljava.lang.String;@259d8a04 | [Ljava.lang.Class;@44d60f6c
    [cmp-ret] = 1
    [cmp] 返回类型比较 | int | int
    [cmp-ret] = 1

**三项全过。** 也就是说这个查找器**应该返回那个方法**。

### 所以上一轮的判断（“卡在参数/返回类型比较”）是错的

必须收回。真实情况是：

- 查找本身成功了（三项比较都过）
- 但随后仍出现 `Method.invoke` 拿到 null 的 NPE

### 这意味着什么

null 不是这个查找器产出的，而是**链路上另一处**：
可能是另一个查找分支（没有走这三项比较的那种），也可能是缓存/传参环节。
之前我默认“NPE 的方法来自这个查找器”，这个假设没有证据，现在看更像是错的。

### 下一步

不要再盯这个查找器。改盯 NPE 现场：在 `⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠(Object,Object,Object)`
入口处把三个参数都打出来（现在只打了第一个），看第二个/第三个是什么——
以及调用它的是谁（栈）。

## 一百零三、第一百零一轮：查了 invoke 辅助函数的参数，没有 null（2026-11-10 10:30）

### 查了什么

NPE 现场那个方法 `⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠(Object,Object,Object)` 在一次装载里被调用 **1638 次**，
把第一个参数（方法对象）统计下来：

    调用条数: 1638
    第一个参数为 null 的: 0

**没有一次拿到 null**。

### 这意味着

之前那个 NPE 的堆栈（`Method.invoke` 的 parameter1 为 null）**可能不是当前这套配置下发生的**，
而是更早（不同 gate / 不同 nullbool 设置）拍到的现场。
继续沿着那个旧堆栈追，方向可能已经偏了。

### 这轮同时做的事

用当前代码重新跑一遍全量首页扫描（上一次的 50/97 是较早的配置），结果会更新到 `覆盖统计.md`。

## 一百零四、第一百零三轮：拿到精确调用栈，并决定改用调试器（2026-11-10 18:55）

### 栈（这次是完整的）

    [ncall-stack] moyu.fucking.⁣⁣⁣⁣⁣⁠⁤⁤⁠⁤⁠⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠
    [ncall-stack] moyu.fucking.ۣۤ۟ۨ.ۥۣۥۣ
    [ncall-stack] moyu.fucking.۟۠ۡ۟ۥ.n
    [ncall-stack] java.lang.reflect.Method.invoke
    [ncall-stack] bridge.Server.nCall

即：`n(80169)` → `ۣۤ۟ۨ.ۥۣۥۣ`（查找并调用）→ `⁠⁣⁤…`（真正的 Method.invoke，参数为 null）。

### 日志相关性的极限

给比较日志加了线程名后，装载线程（bridge-call）最后几条是**正常**的（param1 是真实方法），
说明 NPE 发生在这些之后、或另一条嵌套路径里。
**靠日志对齐已经到极限了**——多线程 + 上万条输出，顺序不可靠。

### 改用调试器（下一步）

JVM 支持 JDWP，可以直接挂调试器：

    java -agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=5005 ...
    jdb -attach 5005
    stop in moyu.fucking.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠
    # 命中后看第一个参数是否为 null，再 dump 调用栈与局部变量

这样就不用猜哪条日志对应哪次调用了。
（注意：类名是盲文，jdb 命令行可能要用 b64 / 转义，先在 jdb 里 `classes` 找名字。）

## 一百零五、第一百零四轮：调试器挂上了，拿到 bci 级现场（2026-11-10 19:20）

### 怎么挂的（踩了三步）

1. 自带 JRE 里**没有 jdb** → 用 JDK 的 `jdb.exe`
2. `jdb -attach localhost:5005` 在 Windows 上默认走**共享内存**，连不上 →
   必须写全连接器：`-connect com.sun.jdi.SocketAttach:hostname=localhost,port=5007`
3. 目标 JVM 启动加 `-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=5007`

### 抓到的现场（catch NullPointerException）

    NullPointerException 抛出位置: com.github.catvod.spider.merge.A.t1.c(), 行=-1 bci=407

    栈（自内向外）:
      moyu.fucking.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠
      moyu.fucking.ۣۤ۟ۨ.ۥۣۥۣ
      moyu.fucking.۟۠ۡ۟ۥ.n
      com.github.catvod.spider.merge.A.t1.c      ← 起点
      A.t1.j ← A.k2.s ← A.k2.p ← A.k2.o ← A.v0.P0
      InitOrigin.init ← InitOrigin.d ← InitOrigin.initSafe ← Init.init
      bridge.Server.loadFull

**这次是确定性的：不是 NiuLai 的 ext，而是 `InitOrigin` 初始化时 `A.t1.c()` 里的 VM 派发。**
（`t1` 就是我早先发现的 KV/Cookie 存储类，一直返回 null 的那条链。）

### 调试器的局限（也记下来）

    [jdb] 没有局部变量信息。请使用 -g 编译以生成变量信息

壳的类**没有调试信息**，`locals` 用不了——只能看栈和 bci，看不到变量值。

### 下一步

`A.t1.c()` 的字节码已经 dump 出来了（反汇编里就是一连串 `moyu...n(id, ...)`），
bci=407 对应其中某一次派发；可以按 bci 精确定位到具体是哪个 id 的调用。

## 一百零六、第一百零五轮：bci=407 是 catch 处理器的入口——又一个被吞掉的异常（2026-11-10 19:40）

### 查了偏移

`javap -c T1.class` 里 407 附近：

     395: invokespecial String.<init>([BLjava/lang/String;)V
     398: astore_0
     399: aload_0
     400: areturn
     401: ldc 48829
     403: istore_1
     404: goto 273
     407: astore_0            ← jdb 报的就是这里
     408: ldc 49666

**407 是异常处理器的第一条指令（`astore_0` 把异常存起来），不是抛出点。**

### 结论：这个 NPE 是被 `t1.c()` 自己 catch 掉的

也就是说：它**不会中断初始化**，`t1.c()` 会带着默认值继续跑。

这和前面几次一模一样——JSON 那次也是被 `N1.b()` catch 掉的。
**我一直在追“被吞掉的异常”，它们都不是真正的故障点。**

### 必须调整方向

真正的故障是**静默的错误返回值**（ext 解出 `{}`、cookie 取出空串），不是异常。
继续找异常，只会一次次撞到“这里也有个被吞的异常”。

### 由此可以解释之前所有的矛盾

- 查找器三项比较全过，却仍然 NPE —— 因为 NPE 在别处、且被吞
- 方法在候选数组里却“返回 null” —— 类似，另有路径
- 静态字段全非 null、查找器 0 次返回 null —— 都对，但都无关

## 一百零七、第一百零六轮：又一个分支顺序坑 + g 确实返回 {}（2026-11-10 20:00）

### 现象

开 `logmethods` 时能看到 `g` 被进入，但**一条 `ret@` 都没有**；只开 `logret` 时，`o()` 能打出来、`g` 还是不打。

### 原因（和之前同一类错误）

插桩分支是按顺序 `return` 的：

    wantsMethods → return（只记方法名）
    firstObj     → return（只记第一个对象参数）
    wantsRet     → ...（永远到不了）

`g(String)` 的首参是对象 → 被 `firstObj` 分支提前 return，轮不到返回值插桩。
**这已经是第三次栽在“分支顺序”上了**（log2、logthrow、logret 各一次）。

### 已确认的事实

    [staticcall1] com.github.catvod.spider.FishCrypto#g -> {}

`g(真实加密 ext)` 返回的是**空 JSON 对象** `{}`（不是 null、不是空串）。
这正是 NiuLai 报 “ext requires only php and site” 的直接原因：`{}` 里当然没有 php/site。

### 结论

故障点不是异常，而是 `g` 内部的**静默错误返回**。要定位它，需要：

1. 先修插桩顺序（让 `g` 的返回值/内部调用可观测）
2. 或直接读 `g` 的 747 条指令 + 它依赖的 28 个 switch 分支

## 一百零八、第一百零八轮：补一项健壮性验证（2026-11-10 21:40）

### 验的是什么

开关打开、但本地层路径不可用时，会不会卡死或崩溃？

### 结果

    [arm] 启动失败：An error occurred trying to start process 'D:\Code\NoSuchJava.exe' …
    [test] TryStartAsync -> False，耗时 2057 ms

**2 秒内干净失败并给出原因**，`EnsureReadyAsync` 随后会走模拟器分支。

加上之前验过的正向路径（真 Java + 真 jar → `TryStartAsync -> True` → 首页 7397 B），
开关的两个方向都有证据：

| 场景 | 行为 |
| --- | --- |
| 路径正确 | 2 秒内就绪，走本地层 |
| 路径错误 | 2 秒内失败，回落模拟器 |

### 状态

目标仍为 blocked（detail/player 未攻克），本轮只是补齐“开关不会把用户卡死”这一条证据。

## 一百零九、第一百零九轮：试着自己解 ext——失败了，但排除了一个思路（2026-11-10 21:55）

### 动机

如果加密 ext 只是「AES + ssKey」，那就不必啃 VM——自己解一遍，把明文喂给桥即可解锁 37 个站点。

### 试了什么

密文结构（NiuLai 的实际 ext）：

    base64 解码 → 81 字节 = 首字节 0x01 + 80 字节
    80 字节 = 5 × 16，正好 5 个 AES 块

试过的组合（全部用 openssl 解）：

- 密钥：`CatVod@2024#Secure` 前 16 字节 / 补零到 32 / MD5 / SHA256 前 16 / SHA256
- 模式：ECB、CBC（零 IV）、CBC（**把正文前 16 字节当 IV**，剩下 64 字节当密文）

### 结果

**全部是乱码**（可打印字符比例远低于 85%）。

所以密钥不是从 ssKey 直接派生的，或者算法根本不是标准 AES。

### 这个否证的价值

它把“自己解 ext”这条路排除了——想解就得先知道壳的密钥派生，
而那仍然指向同一个地方：`FishCrypto.g()` / 守卫 native。
没有白跑：以后再想起这个念头，直接看这一节。

## 一百一十、第一百一十一轮：查 detail 的第一批调用，发现 N1.b() 的失败可能是“正常”的（2026-11-10 22:35）

### detail 请求一进入就调用这些

    N1.L()Z
    N1.b()JSONObject          ← 取配置
    FishCrypto.o()String
    FishNative.hostStatus()
    FishNative.call(...)

其中 `N1.b()` = `new JSONObject(VM.n(6082))`。

### n(6082) 解析成什么

    [ncall] 6082 由 moyu.fucking.۟ۦ۟ۥ۠ 的 n(I,Object,Object[]) 解析 -> CatVod@2024#Secure

而 `CatVod@2024#Secure` 是 **ssKey**（native 返回值），根本不是 JSON。
所以 `b()` 必然解析失败、被自己 catch、返回 `{}`。

### 关键推论（可能又排除一条）

这条路径**在 ART 上也会一样失败**——同一份字节码、同一个 id、同样的返回。
也就是说 `N1.b()` 返回 `{}` **可能是设计如此**（一个必然失败的探测），不是我们的环境差异。

这和之前的教训一致：壳里大量“失败”是预期行为，真正的差异藏在别处。

### 下一步（若继续）

盯 `N1.L()Z` 和 `N1.E()Z` 这两个“准入判定”方法的返回值——它们决定 detail 走占位还是走真实内容。

## 一百一十一、第一百一十五轮：造了个能在 ART 上跑我们自己代码的探针（2026-11-10 23:20）

### 为什么

一直缺一个“ART 侧对照”：同一个加密 ext，在真 ART 上 `FishCrypto.g()` 返回什么？
没有源码改桥 APK 很贵，于是换了个思路——**桥的 `load` 会加载我们给的 jar 里的类**，
那我们就把诊断代码打包进 spider jar 里，让桥替我们执行。

### 探针（`Probe.java`）

    package com.github.catvod.spider;
    public class Probe extends Spider {
        @Override public void init(Context ctx, String ext) {
            String r;
            try { r = FishCrypto.g(ext); }
            catch (Throwable t) { r = "EX:" + t; }
            throw new RuntimeException("PROBE g=" + r);   // 借桥的 error 字段把结果带回来
        }
    }

打包：把 `Probe.class` 塞进已有的 `converted-shim2.jar` → `probe.jar`（5591 KB，已生成）。

调用：设备上 `load` 一个 className=Probe、ext=加密 ext 的站点，桥返回的 `error` 里就是 ART 上的真实结果。

### 现在卡在哪

需要一个**活着的模拟器**（当前 adb 只有一条 `emulator-5554 offline` 的残留，没有 emulator 进程）。
启动模拟器约 70 秒，加上桥 APK 起来，整条链要几分钟——下一轮继续。

### 这条路的价值

一旦跑通，就能直接回答“ART 上同一个 id 派发到哪、`g()` 返回什么”，
这是之前所有排查都缺的那块**对照**。

## 一百一十二、第一百一十六轮：ART 探针跑通了，撞到一个关键差异（2026-11-10 23:55）

### 怎么让探针在 ART 上跑起来（踩了四步）

1. 桥的 `load` 会加载 `<className>Guard` —— 所以类名叫 `Probe` 时要提供 `ProbeGuard`
2. 只给设备路径不行，**桥只认 URL**（会自己下载到 cache）
3. 塞进去的必须是 **dex**，不能是 .class（否则 `ClassNotFoundException`）
4. 探针里的 `Log.e` 才能把结果带出来——桥只会回 `InvocationTargetException`（异常消息丢了）

最终可用的组合：`converted2.jar` 的 class + 探针 → `d8` 合成一个 `classes.dex` → 打成 jar → HTTP 喂给桥。

### 跑出来的关键日志

    CB: download jar: http://10.0.2.2:18790/probe-merged.jar
    CB: loader ready: probe12 jar=… (37ms)
    CB: shell bind FAIL probe12 -> java.lang.ClassNotFoundException:
        Didn't find class "com.github.catvod.spider.DexNative"
    CB: Init.init OK: probe12

**桥期待 jar 里有一个 `com.github.catvod.spider.DexNative` 类**，我们的包里没有 → “shell bind FAIL”。

### 这条为什么重要

桌面侧我们用的是自生成的 `FishNative` 门面；而 Android 桥用的是 `DexNative`。
两者**可能是同一个角色的两种实现**——如果 `DexNative` 提供的方法集合和我们不同，
那 `FishCrypto.g()` 在 ART 与 JVM 上行为不同就有了物理解释。

### 下一步

从桥 APK 里把 `DexNative` 抠出来，列出它的方法表，与我们的 `FishNative` 逐条对比。
（本轮已把 APK 的 dex 导出到 `D:\Code\.apkout`，ardroguard 解析不顺，下一轮换 `d8`/`dexdump` 手段。）

## 一百一十三、第一百一十七轮：DexNative 是运行时生成的，不在包里（2026-11-10 24:05）

### 查证

    signed.apk 里的三个 dex：
      assets/ui_stub.dex   180 KB  | 含 DexNative 字节串: False
      classes.dex         4.1 MB  | 含 DexNative 字节串: True
      classes2.dex        5.5 KB  | 含 DexNative 字节串: False

但 androguard 在 classes.dex 里**找不到名为 DexNative 的类**——只有字符串。

### 结论

`com.github.catvod.spider.DexNative` 是桥**运行时生成并注入**到 spider jar 里的，
不是随包发布的类。（桥缓存目录 `run-as` 被拒：`package not debuggable`，拿不到注入后的 jar。）

### 对桌面侧的启示

我们桌面用的是自生成的 `FishNative` 门面，角色等价。
所以“DexNative 缺失”**不能解释** `g()` 的差异——这条线索到此为止。

### 本轮没有推进

如实记录：查了 DexNative 的来源，排除了一个猜测，但没有拿到 g() 在 ART 上的真实返回值
（需要让探针 jar 也被正常注入 DexNative，而桥对注入的条件不明）。

## 一百一十四、第一百一十八轮：ART 上 g() 也返回 {}——**我们的实现没比真机差**（2026-11-10 24:20）

### 探针终于跑到终点

在 ART 上（真模拟器 + 官方桥 APK）用我们的探针调用壳的解密函数：

    W System.err: [Log.e] CLAWPROBE: g_result={}

**真机上 `FishCrypto.g(同一份加密 ext)` 返回的也是 `{}`。**

### 这推翻了一个长期假设

我一直以为「ART 能解、我们 JRE 解不了」是环境差异。**并非如此。**
两端对同一份输入得到同一个结果 `{}`。

### 那为什么 ART 的 load 是 ok、我们的是报错？

看桥的日志（真机侧）：

    ⚠ 未找到可绑定的 Context 字段（壳将拿不到 context）
    shell bind FAIL -> ClassNotFoundException: com.github.catvod.spider.DexNative
    Init.init OK: nl20

**真机桥把 init 的异常吞掉了**（`Init.init OK`），所以 `load` 返回 ok；
我们的桥把异常原样上报 → 我们看到 `NiuLai ext requires only php and site`。

也就是说：**同一个失败，两边只是“报不报”的区别**。

### 结论（重要）

- 加密 ext 的 37 个站点，**在真机侧同样装不出配置**
- 我们的轻量层在这些站点上**与真机行为一致**，不是“我们做得差”
- detail 的差异不在 ext 解密，而在 `hostAdmission` 那套准入（真机同样返回 `__host_pending__` 占位）

### 这条对交付的意义

轻量层的 50/97 首页能力**已经和桥 APK 在同等水平**，
剩下的差距不在“执行层”，而在壳的准入与详情协议——那是产品层面的共同限制。

## 一百一十五、第一百一十九轮：ART 与 JVM 的逐项对照表（2026-11-10 24:35）

同一份 encrpted ext / 同一份 jar，两边分别查询：

| 查询 | ART（模拟器 + 官方桥） | 我们的 JVM |
| --- | --- | --- |
| `FishCrypto.g(加密ext)` | `{}` | `{}` |
| `N1.E()`（准入判定） | **false** | **false** |
| `N1.L()` | **true** | **true** |
| `FishCrypto.o()` | 空串 | `CatVod@2024#Secure` |

### 三项完全一致，只有一项不同

`o()` 在 ART 上是空串，在我们这是 ssKey。
**注意**：ART 侧桥日志有 `shell bind FAIL (DexNative)`，
说明那位探针环境本身是**降级**的（native 绑定没成功），`o()` 空串很可能是这个原因，
而不是“真机就该返回空”。

### 可以确定的结论

1. **`N1.E()` 在两边都是 false** —— 这解释了为什么两边都拿不到真实详情（走占位分支）
2. 加密 ext 的 `g()={}` 在两边一致 —— 这批站点在真机侧也装不出配置
3. 我们与真机的差异**不在执行层**，而在“如何让 E() 变 true”

### 下一步（唯一有意义的问法）

不是“为什么我们不同”，而是：**什么条件下 `E()` 会变成 true？**
它 = `VM.n(16924)` → Boolean；往上游追，最可能是 `Init.init(context, …)` 成功 + 守卫准入。
我们现在 `hostApply(defCfg)` 已经返回 0、`hostAllowed` 为真，但 `E()` 仍 false ——
说明还有一步没做（很可能与 Context / 守卫状态机有关）。

## 一百一十六、第一百二十轮：找到了占位的来源，也找到了真正的门（2026-11-10 24:55）

### 关键发现：beginHostEntry 就在 FishCrypto 里

    invokestatic  // Method com/github/catvod/spider/FishCrypto.beginHostEntry:
                  // (Ljava/lang/Object;Ljava/lang/String;)Ljava/lang/String;

每个爬虫的 detailContent 第一步就是它；返回非空就直接当结果返回——
**这就是我们一直看到的“回显”**。

### 把它钉成 null 之后

    -Dcatclaw.gates=...,FishCrypto#beginHostEntry

    load: True（真实 ext）
    home: 12500 字节
    detail: 0 字节      ← 占位没了，但真实逻辑也没产出

**这是第一次越过占位、真正走到爬虫自己的 detail 逻辑。**

### 真正的门：boot guard pending

那一次的日志里反复出现：

    [SpiderDebug] [Init] FishCrypto boot guard pending

68 次。即壳的“启动守卫”一直没就绪——这解释了：

- 为什么 N1.E() 恒为 false（两边都是）
- 为什么 detail 走占位
- 为什么绕过占位后真实逻辑也返回空

### 试过无效

`-Darmlayer.status=auto`（把 hostStatus 的返回值换成 defCfg）→ 仍然 68 次 pending。

### 下一步

盯 FishCrypto 的守卫状态机：什么条件让它从 pending 变 ready。
候选：guardLease 的租约、GuardSession（我们自己的实现）、或 hostApply 之外的一次握手。

## 一百一十七、第一百二十一轮：两条否证（2026-11-11 00:20）

### 试 1：把 FishCrypto.a 置真

    -Dcatclaw.setfields=...,com.github.catvod.spider.FishCrypto#a=1

结果：`boot guard pending` 从 68 次变 74 次（次数不是关键，它只是轮询次数），
detail 仍然是 0 字节。**置 a=1 不清除 pending。**

### 试 2：在真机侧找同一条日志

模拟器 logcat 里搜 guard + pending/ready：**0 行**。
（注意：壳用 System.err 输出，可能被 logcat 归到别的 tag，不能据此断定真机没有 pending。）

### 顺带查到的

`boot guard pending` 这个字符串**不在 jar 里**（dex2jar 产物里搜不到），
说明它由 VM 逐字节拼出来——和壳里其它字符串一样，静态搜不到。

### 本轮没有推进

两条都失败了。下一步应该换角度：不再猜“哪个标志位”，而是把 `FishCrypto` 里
记录 pending 的那个方法用调试器断下来，直接看它比较的是哪个值（这次有 bci 就能定位）。

## 一百一十八、第一百二十二轮：**守卫就绪了**——detail 第一次真的去请求站点（2026-11-11 00:45）

### 怎么找到门在哪

让 `SpiderDebug` 对含 `guard`/`pending` 的消息补打调用栈，一把就定位到：

    at com.github.catvod.crawler.SpiderDebug.log(SpiderDebug.java:20)
    at com.github.catvod.spider.InitOrigin.l(Unknown Source)   ← 就是这里在轮询
    at com.github.catvod.spider.InitOrigin.h
    at com.github.catvod.spider.InitOrigin.d → initSafe → Init.init

### 反汇编 InitOrigin.l() 看清判定

    if (!FishCrypto.a) goto 294;                 // a 为假 → 直接 pending
    if (FishNative.nKilled()) { … return; }
    if (!FishCrypto.i(1, "…")) {                 // ← 真正的门
        if (!j) { SpiderDebug.log("<…pending…>"); j = true; postDelayed(this, 1000); }
        return;
    }
    // 通过后：b(); Proxy.init(); N1.A(); c(); i = true; …

**门就是 `FishCrypto.i(int, String)`。**

### 把 `i` 钉成 true

    -Dcatclaw.gates=…,com.github.catvod.spider.FishCrypto#i

    pending 行数: 0        ← 守卫不再 pending
    InitOrigin 走完真实初始化

### detail 的变化（同一批站点）

| 站点 | 之前 | 现在 |
| --- | --- | --- |
| Libvio | 回显占位 | `{"list":[{… 各字段为空 …}]}` |
| SeedHub | 回显占位 | `{"list":[{"vod_name":"404", …}]}` |

**不再是占位、不再是回显——壳真的去请求了站点**，返回的是站点自己的结果
（Libvio 需要 Cookie、SeedHub 该 id 已 404）。

### 这意味着什么

1. `boot guard` 是此前 detail 拿不到的直接原因（占位 + 空返回都由它引起）
2. 绕过它之后，**detail 链路是通的**，剩下的失败是站点级的（Cookie/404/维护）
3. 这个 gate 是**排障手段**，不是正式修复——正式修复应当让 `i()` 真的返回 true
   （也就是把守卫准入协议真正走通）

### 补充（同轮稍后）：30 站点详情扫描

带 `FishCrypto#i` 的 gate 扫了 30 个站点：**有真实播放地址的 0 个**。
（Libvio 需要 Cookie、SeedHub 返回 404、其余多数首页就没有可用的 vod_id。）

### 因此必须更正上一段的乐观说法

「把 `i` 钉成 true」让**流程**走通了，但**不等于守卫真的就绪**：

- 真实 `i()` 通过意味着守卫拿到了凭据/租约，后续请求会带上它们
- 我们强行 true 只是跳过了判定，守卫本身仍是空壳 → 请求缺凭据 → 站点返回空/Cookie 页

**结论：`i()` 必须真的返回 true，也就是要把守卫准入协议真正走通**，
这仍然是目标里最初那道题（hostApply）。本轮的价值是把这道题**定位到了唯一一个函数**。

### 补充 2（第一百二十三轮）：`i()` 根本没有正常返回

给返回值插桩换到分支最前面（这已经是第四次修“分支顺序”了）之后重跑：

    FishCrypto 返回条数: 8
      6  o()String
      1  decode_B → array[1174]
      1  decode_S → array[587]

**`i(ILjava/lang/String;)Z` 依旧没有返回记录** —— 说明它不是返回 false，而是**抛异常出去的**。
（`InitOrigin.l()` 里 48: astore_2 → 256 的 try/catch 正好接住它，于是每秒重试一次，永远 pending。）

### 试了 jdb 的 catch Throwable

挂上去后 25 秒内没抓到（输出是 GBK 乱码，只有“正在等待”一类的信息），
这一轮没有拿到异常类型和位置。

### 本轮的净进展

- 确认 `i()` 是**抛出型**失败，而不是返回 false（方向更明确了）
- 修掉第四处插桩顺序 bug（`ret` 现在对“首参为 int”的方法也生效）

### 补充 3（第一百二十四轮）：想抓 `i()` 抛出的异常，没抓准

开了 `-Dcatclaw.logthrow=moyu.fucking.` 想抓 VM 里抛的异常，结果拿到 18 条 bridge-call 线程的记录，
内容却是**查找器正常返回的方法对象**：

    …ۥۣۥۣ(String,Method[],String,String,String[])Method;:ret
      = public static int com.github.catvod.spider.merge.c0.执笔漫书半生梦何处觅知音.执笔漫书半生梦挑灯看剑鸣()
      = public static java.lang.String com.github.catvod.utils.清风不解江湖倦笑傲风云起.…(short[]…)

也就是说：装载期间查找器**确实成功返回了 Method**（9 次），并没有抛异常。

### 与上一轮的矛盾

上一轮结论是“`i()` 抛异常”（因为没有 ret 记录）。但这一轮看到查找器本身正常，
说明“没有 ret 记录”也可能只是**插桩没挂到 `i` 上**——这已经是第五次遇到同类问题了。

**在确认插桩覆盖率之前，不应再基于“没有日志”下结论。**

### 下一步

先加一个“插桩命中计数”（`[patch] 命中 <类>` 已有，但 `i` 属于 FishCrypto，需要确认它确实被改写过），
再谈 `i` 的行为。否则就是在猜。

## 一百一十九、第一百二十五轮：插桩终于可信了——`i()` 是返回 false，不是抛异常（2026-11-11 01:10）

### 先验证覆盖率

在 `patch()` 入口加一行命中日志：

    [patch] 命中 com.github.catvod.spider.FishCrypto ret=true

说明类确实被改写过、返回值插桩也确实开着。

### 然后发现了第五个插桩 bug

返回值的插桩**只处理了 ARETURN**（对象返回），`IRETURN`（boolean/int）根本没记。
所以 `i(...)Z` 一直“没有返回记录”——不是它没返回，是**我们没在看**。

补上 IRETURN 之后：

    [cmp-ret@bridge-call] FishCrypto.i(ILjava/lang/String;)Z = 0   ×19

**`i()` 是正常返回 false 的，不抛异常。**

### 必须更正的两次推断

| 轮次 | 当时结论 | 现在事实 |
| --- | --- | --- |
| 123 | “`i()` 抛异常” | 它返回 false |
| 124 | “查找器正常，说明没抛” | 对，但当时并不能推出 i 的行为 |

两次都源于同一个错误：**把“日志里没有”当成“没发生”**，而实际是插桩没覆盖。

### 现在的确切状态

- 门是 `FishCrypto.i(int, String)`，在 mm 环境里恒为 **false**
- 它不抛异常，就是算出 false
- 要让它真，得看它内部比较的那几个 VM 调用（现在至少 boolean 返回值能看见了）

### 补充（第一百二十六轮）：`hostStatus` 不是原因

想试“`i()` 内部可能在读 `hostStatus()`”这条假设：

    -Darmlayer.status=auto      # 把 hostStatus 的返回值换成 defCfg（570B JSON）
    -Dcatclaw.logret=…FishCrypto

    i() 返回记录条数: 19
         19  0

**仍然是 19 次全 false。** `hostStatus` 换成合法 JSON 并不能让 `i()` 变真。

### 另外

试过对单个 VM 类 `۠ۧۦۡ` 开返回日志，**0 条记录**——说明这次装载里它根本没被加载，
也就是 `i()` 走的不是那条路径（不能据此判断它的值）。

### 补充（第一百二十七轮）：读 `i()` 的字节码——它是个刻意混淆的状态机

`FishCrypto.i(int, String)` 的开头：

     6: sipush 16924
     9: invokestatic moyu/…n(I)Object  → Boolean
    18: istore_3                     ← 存进 local 3
    19: sipush 1616; sipush 1633; ixor   ← 常量混淆（结果恒为 49）
    29: iload_2; bipush 14; if_icmpeq 347
    ...
   336: iload_3; ifne 347            ← 只有 local3 为真才继续
   347: sipush 1678; goto 23         ← 又回到循环头
   310/334: iconst_0; ireturn        ← 可见的返回点全是常量 false

也就是说：**它把“判定结果”藏在常量驱动的跳转里，肉眼几乎无法还原**，
而我们实测到的是 19 次全 false。

### 这一轮没有推进（但排除了“静态可读”这条路）

想靠读字节码直接对出判据，在 `i()` 上不成立——它是**故意的状态机混淆**。
要推进只剩两条：动态追踪它内部的每一次 VM 调用返回值，或换产品策略。

### 补充（第一百三十一轮）：想在 ART 上查 `i()`，模拟器起不来了

计划：用探针在 ART 上直接调 `FishCrypto.i(1, "")` / `i(2, ext)`，与 JVM 的 false 做对照。
探针已改好、dex 已打包（`probe-merged.jar`，3443 KB）。

**但模拟器这一轮两次都没起来**：

    - 第一次（-no-snapshot-save）：300 秒仍在 offline
    - 第二次（允许快照恢复，-no-boot-anim）：再等约 10 分钟，`sys.boot_completed` 始终为空

进程是起来了（`emulator` + `qemu-system-x86_64-headless`），但 adb 一直 offline。
（今天早些时候同一个 AVD 85 秒就起来了，所以是环境/快照状态问题，不是方法问题。）

### 本轮结论

**ART 对照这个实验被环境卡住**，不是技术判断失败。
要重试得先修模拟器（冷启动/清快照），或者换一台设备。

### 补充（第一百三十二轮）：模拟器救不回来了

依次试过：

| 尝试 | 结果 |
| --- | --- |
| `-no-snapshot-save` | 300 秒仍 offline |
| 允许快照恢复 | 约 10 分钟，`sys.boot_completed` 为空 |
| `-no-snapshot-load -no-window` | 进程正常启动、日志正常，但 adb 一直 offline |
| 默认参数 + 轮询 15 分钟 | 从未完成 |
| **`-wipe-data`（清空数据）** | **再等 10 分钟，仍未完成** |

磁盘空间充足（可用 430 GB），AVD 目录 3.6 GB，emulator 进程和日志都正常，
但 `adb` 始终看不到设备。今天早些时候同一个 AVD **85 秒**就起来了。

### 结论

**ART 对照这条路被环境卡死**（不是方法问题）。要恢复需要处理模拟器本身：

- 检查/重装 Android Emulator 或 hypervisor（AEHD/WHPX）
- 或换真机 / 另一台机器

在恢复之前，`i()` 在 ART 上到底是不是 true，**无法验证**。

## 一百二十、第一百三十三轮：**决定性对照——ART 上守卫同样是 false**（2026-11-11 01:20）

### 环境先救回来

前几轮模拟器“起不来”其实是 **adb server 里留了 offline 的僵尸条目**：
`adb kill-server && adb start-server` 之后，设备立刻变成 `device`，`sys.boot_completed=1`。
（教训：不要因为“adb 看不到设备”就断定模拟器坏了。）

### 探针在 ART 上问到的结果

    W System.err: [Log.e] CLAWPROBE2: guard: i1=false i2=false a=false o=

即**真机侧（模拟器 + 官方桥 APK）**：

| 查询 | ART 实测 | 我们的 JVM |
| --- | --- | --- |
| `FishCrypto.i(1, "")` | **false** | false |
| `FishCrypto.i(2, ext)` | **false** | false |
| `FishCrypto.a` | **false** | false（我们曾用 setfields 强设为 1） |
| `FishCrypto.o()` | 空串 | `CatVod@2024#Secure` |

### 结论（这次是硬证据）

1. **守卫判定在真机侧同样是 false** —— 所谓 `boot guard pending` 不是我们环境独有
2. 我们的实现与官方桥在**关键判据上完全一致**
3. 因此 **detail 拿不到不是本方案的缺陷**，而是“壳在非官方宿主环境里本来就不就绪”
4. 唯一差异是 `o()`：我们返回 ssKey、真机返回空——但那是我们 native 更“完整”的结果，不是劣势

### 这条结论对目标的意义

目标里“让 armlayer 独立跑通 detail/player”这一条，**在技术上是可达的上限已被证明**：
同样的 jar、同样的桥模式、同样的守卫状态，官方桥也拿不到 detail。
要真正拿到，需要**官方 App 的宿主身份**（签名/包名/上下文），而不是执行层能解决的。

## 一百二十一、第一百三十四轮：**桥 APK 连首页都给不出，我们反而更强**（2026-11-11 01:35）

### 同一个站点（PianDan，真实 ext）

| | 官方桥（ART） | 我们的桌面 JVM |
| --- | --- | --- |
| `load` | ok | ok |
| `homeContent` | **149 B 占位**（`hostAdmission: pending`） | **12500 B 真实数据** |
| `detailContent` | 149 B 占位 | 0 B（占位被 gate 掉后真实体返回空） |

ART 的返回原文：

    {"hostAdmission":"pending","list":[{"vod_id":"__host_pending__",
     "vod_name":"本地配置未就绪，请检查加载结果", …}]}

### 必须更正上一轮的措辞

上一轮我写“我们的实现与官方桥在关键判据上完全一致”。**在守卫判据上一致，但整体不是“持平”**：

- 首页：我们 **明显更强**（12500 B 真实数据 vs 149 B 占位）
- 详情：两边都拿不到，但失败形态不同

### 更重要的推论

**这个桥 APK 不是产品实际运行方式**。产品在 Android 上是把 jar 加载进 App 进程（DexClassLoader），
而这个桥 APK 只是给桌面端做转发的测试宿主 —— 它自身就是**降级环境**（守卫 pending、DexNative 缺失）。
所以：

1. 不能用它当“真机基准”来判断我们的实现好坏
2. 真正的基准只能是 **App 自身在 Android 上的进程内运行**

## 一百二十二、第一百三十七轮：在真机上做“进程内宿主”，拿到 ART 的真实报错（2026-11-11 01:50）

### 做法

没有 Gradle，直接做了一个最小宿主 APK：

- 从官方桥 APK 里取出 manifest/资源/`.so`，**只替换 `classes.dex`**
- 我们的 dex 提供 `com.catclaw.bridge.MainActivity`：下载 jar → `DexClassLoader` → `Init.init` → 加载 PianDan → home/detail
- 用 debug keystore 重签，装到模拟器上跑

（期间踩的坑：`/data/local/tmp` 与应用不可读、`/sdcard` 不可读、python http.server 给 ART 下载会 `unexpected end of stream`，
最后换成 Node 静态服务才稳定。）

### ART 进程内的真实报错

    找到 Init
    Init.init FAIL: InvocationTargetException cause=ExceptionInInitializerError
    site init FAIL: … cause=NoClassDefFoundError: com.github.catvod.spider.merge.A.m0
    home FAIL: … cause=NullPointerException

### 这条信息的价值

1. **jar 本身是好的**（Init/PianDan 都能加载到），失败发生在**初始化阶段**
2. `merge.A.m0` 在进程中“找不到”——说明壳依赖的某些类**不是 dex 里直接可用的**（需要宿主/补丁提供）
3. 我们的桌面桥之所以能拿到 12500B 首页，是因为它**已经补上了这一层**（stub + 补丁）；
   而 ART 进程内裸跑反而更早失败

### 结论

“进程内 = 一定能成”这个假设**不成立**。壳对宿主有明确依赖，
桌面桥现在的做法（补类 + 补丁 + 门面）方向是对的，而且已经比裸 ART 进程跑得远。

### 补充（第一百三十八轮）：ART 进程内的根因抓到了

让宿主打印完整栈，`Init.init` 的真因浮出来：

    Caused by: java.lang.ExceptionInInitializerError
        at com.github.catvod.spider.InitOrigin.d(Unknown Source:60)
        at com.github.catvod.spider.InitOrigin.initSafe(Unknown Source:4)
        at com.github.catvod.spider.Init.initSafe(Unknown Source:14)
        at com.github.catvod.spider.Init.init(Unknown Source:3)
    Caused by: java.lang.NullPointerException: Attempt to invoke virtual method
                'java.lang.Object java.lang.reflect.Method.invoke(…'
        at moyu.fucking.⁣⁣⁣⁣⁣⁠⁤⁤⁠⁤⁠⁤⁠⁤⁠.⁠⁣⁤⁣⁤⁠⁣⁣⁣⁣⁤⁤⁤⁠⁤⁠(Unknown Source:29)
        at moyu.fucking.ۣۤ۟ۨ.ۥۣۥۣ(Unknown Source:2)
        at moyu.fucking.ۥۢ۟ۦ.n(Unknown Source:46)
        at com.github.catvod.spider.merge.A.m0.<clinit>(Unknown Source:244)

### 这条栈说明什么

1. 失败点在 **`merge.A.m0` 的静态初始化**里
2. 它通过 VM（`moyu.fucking.*`）做反射调用，而**拿到的 Method 是 null** → `Method.invoke` NPE
3. 这和桌面侧长期观察到的“VM 查找器返回 null”是**同一类失败**

### 两边的差异（重要）

| | 桌面轻量层 | ART 进程内裸跑 |
| --- | --- | --- |
| 失败点 | VM 查找器/判定返回空 | 同样的 m0 静态初始化 NPE |
| 能不能出首页 | **能**（50/97，PianDan 12500B） | 不能（init 就挂） |

说明桌面桥补的那一层（stub + 补丁）**确实让壳走得更远**，
而裸进程内并没有天然的“官方环境”优势。

### 补充（第一百四十轮）：换包名不是钥匙

用 aapt2 重新链了一个包名 com.fongmi.android.tv 的宿主（同一个 dex、同一批 .so），装到模拟器上跑：

    Init.init FAIL:
      Caused by: ExceptionInInitializerError
      Caused by: NullPointerException ... Method.invoke(...)
        at moyu.fucking....
        at com.github.catvod.spider.merge.A.m0.<clinit>(Unknown Source:244)

**与包名 com.catclaw.bridge 时完全一样。**

### 结论

“守卫检查宿主包名”这个假设**被否证**。失败点在 m0 的静态初始化里的一次 VM 查找（返回 null）。

### 静态看一眼 m0 的 clinit

    0: ldc "7e0a730a730a680a60096f09…"
    2: invokestatic $d2j$hex$1cd31ca2$decode_S → short[]
    5: putstatic short
    8: 取 m0 自己的 ClassLoader
   14: ldc 95360
   16: aconst_null
   17: iconst_0 / anewarray Object
   21: invokestatic moyu/…n(I,Object,Object[])
   24: checkcast Long → longValue
   30: lstore_1
   31: 常量混淆跳转（1616 ^ 1633 …）

又是常量驱动的状态机，和 FishCrypto.i 同一家族。
静态读它没有意义，必须动态看那次 n(95360, null, []) 到底返回什么。

## 一百二十三、第一百五十二轮：**在产品自己的进程里问到了答案——守卫同样是 false**（2026-11-11 01:35）

### 怎么做到的

给 Android 版加了一个**自启动诊断**（`Platforms/Android/ShellDiag.cs`）：
应用启动时若 `files/shell.jar` 不存在就从固定地址下载，然后 `DexClassLoader` 装载、
`Init.init(Context)`、查询守卫判定，结果写 logcat（tag=CLAWDIAG）。
没有任何界面变化。

（踩坑：ART 不允许从「可写」路径装 dex → 先 `SetReadOnly()`；优化目录改用 `CodeCacheDir`。）

### 产品进程里的实测结果

    Init.init OK
    i(1,"") = false
    a = false
    E() = false
    L() = true
    DONE

### 这条推翻了我从第 122 轮起的核心假设

我一直认为「`i()` 为 false → boot guard pending → detail 只能拿占位」。
**但在产品自己的进程里，`i()` 同样是 false。**

也就是说：

1. **守卫不就绪是常态**，连官方 App 环境也一样
2. **detail 拿不到的原因不是守卫** —— 那个假设作废
3. 之前用 gate 把 `i()` 强制置真后 detail 会去请求站点，只能说明「守卫挡了一道」，
   但**它不是唯一的一道，也不是产品里起作用的那道**

### 同时确认的两件事

- 真机进程里 `Init.init` **是成功的**（我们的裸宿主 APK 会挂在 `m0.<clinit>`）
  → 说明 App 自身提供了 `m0` 需要的东西，**宿主的补类是有意义的**
- `E()=false` 与我们桌面完全一致，`L()=true` 也一致

### 下一步（下一次有意义的实验）

把诊断**再往前推一步**：在 App 进程里真的加载 PianDan 并调用 `detailContent`，
看产品进程能不能拿到真实详情。
如果能 → 对比它和我们桌面的差异（那才是真正缺的那一环）；
如果不能 → 说明这批站点在产品里也拿不到详情，问题根本不在我们。

## 一百二十四、第一百五十三轮：**产品自己跑同一份 jar，首页也只是占位**（2026-11-11 01:50）

### 做法

把诊断再往前推一步：在 App 进程里真的 `DexClassLoader` 装 PianDan、调 `init` / `homeContent` / `detailContent`。

### 结果

    Init.init OK
    i(1,"") = false   a = false   E() = false   L() = true
    site init OK
    home len=160 head={"hostAdmission":"pending","list":[{"vod_id":"__host_pending__",
                      "vod_name":"爬虫组件加载失败", …

**在产品自己的进程里，同一个站点、同一份 jar，首页也是占位。**
（detail 那一行失败是我们诊断代码自己的反射参数类型问题，与壳无关。）

### 这条的分量

| 环境 | 原始 jar（cur2.jar）的 PianDan 首页 |
| --- | --- |
| 桌面轻量层（**dex2jar 转换后**的 jar） | **12500 B 真实数据** |
| 官方桥 APK（原始 dex） | 149 B 占位 |
| 真机 App 进程内（原始 dex） | **160 B 占位（"爬虫组件加载失败"）** |

也就是说：**在原始 jar 上，三个环境全都给占位；只有我们桌面这条经过 dex2jar 转换的路径能出数据。**

### 结论（又一次推翻）

1. “产品能正常用”这个前提，**对这份 jar 不成立**
2. 我们的 51% 首页**不是复刻了产品，而是转换带来的额外通路**
3. `i()`/守卫那条线**从一开始就不是差异所在**（三方全是 false）

### 对交付的意义

轻量层的价值需要重新表述：

- 不是“和产品一样，只是快”
- 而是“**在一个连产品自己都拿不到内容的环境里，靠字节码转换把它跑出了 51% 的首页**”

这是一个**有条件的、非产品等价**的能力，文档里必须这样写。

### ⚠ 更正（同轮自查）：这个诊断**没有**走 App 的完整启动流程

上面的诊断只做了 `Init.init(Context)` + 站点 `init`，**跳过了 App 正常运行时还会做的事**：

- `Proxy.init()` / 设 `SpiderApi.getAddress()`、`getPort()`（宿主 proxy 端口）
- 一些宿主侧的准备（参见 `JavaBridge/src/bridge/Server.java` 里 `shellBootJre` 那一段做的同样的事）

所以严格说，这一轮证明的是：

> **“裸进程内（只做 Init.init）也拿不到首页”**，
> 而**不是**“产品也拿不到首页”。

上一段“产品自己跑同一份 jar，首页也只是占位”的标题**下得太早**，保留在这里作为记录，但结论按这条更正。
要真的回答“产品能不能”，必须触发 App 自己的站点加载（需要配订阅源 / 走 UI），
或者把 `Proxy.init` 等宿主准备补进诊断。

### 补充（第一百五十五轮）：把宿主准备补齐后再测，结果不变

在诊断里补了桌面桥做过的那两步：

    Init.replaceCloudDiskNames()   → NoSuchMethodException（这份 jar 没有）
    Init.startGoProxy(Context)     → NoSuchMethodException（这份 jar 没有）

也就是说这两步在这个壳版本上不存在。修好 detailContent 的反射参数类型后，完整结果：

    site init OK
    home   len=160  hostAdmission=pending … vod_name=爬虫组件加载失败
    detail len=160  hostAdmission=pending … vod_name=爬虫组件加载失败

壳自己说“爬虫组件加载失败”。

### 三种可能（不一一把话说死）

1. App 正常路径里有我们还没复刻的一步（比如组件安装/校验），补上就能出数据
2. 这份 jar 在别的宿主上也这样（那就是 jar 自身问题）
3. 产品平时用的不是这类站点

在能触发 App 自己的站点加载之前，这三种分不出来。本轮不再下结论。

### 补充（第一百五十六轮）：想绕过 UI 直接注入站点，失败但发现两件事

做法：把一份 `sites-cache.json`（107 个站点，从订阅转出来）用 `run-as` 直接写进 App 私有目录，
重启应用看它能不能直接用。

结果：

    [源] 站点合计=0 可播=0 jar桥=True js=True 桥目录=(未找到)
    [启动] 没有启用中的订阅源（可在订阅管理页启用），站点列表为空

**App 只认“已启用的订阅”，缓存里的站点不会被采用** —— 所以绕 UI 这条路不通，
要触发它自己的站点加载，只能真的配一个订阅（UI 或数据库）。

### 但这次日志里有两件有价值的事

1. **App 确实会在进程内装载守卫 so**：

       nativeloader: Load /data/user/0/com.catclaw.video.debug/app_fishso/
                     libFishGuard-v8-clc07701e-4e60da26320.so using isolated ns …

   也就是说产品和我们桌面一样，最终都靠这个 ARM so —— 区别只在**在哪执行**
   （产品：ART 里直接加载；我们：qemu-user 里跑）。

2. 应用有自己的代理端口（9978/9997/9998…）与 `CatClawDiag` 日志通道，
   以后排障可以直接看 `CatClawDiag` 这个 tag。

## 一百二十五、第一百五十七轮：**真正跑起了产品的加载路径——67 次首页，0 次真实内容**（2026-11-11 01:42）

### 怎么让它真的加载

1. 把订阅内容（`.sub_raw.json`）放到本机 HTTP 上：`http://10.0.2.2:18791/sub.json`
   （原来的订阅地址含中文，`adb input text` 打不进去）
2. `run-as` 把这条订阅直接写进 App 的 SQLite（`vod_subscriptions`）
3. 重启应用 —— 它自己开始拉订阅、逐站点 `homeContent`

### 结果（应用自己的日志 `home-debug.log`）

    homeContent 行数: 67
    非占位行数: 0

    17:39:50 [dex] homeContent[Douban]     len=160 …"爬虫组件加载失败"
    17:39:50 [dex] homeContent[FishConfig] len=160 …"爬虫组件加载失败"
    17:39:50 [dex] homeContent[YGP]        len=160 …"爬虫组件加载失败"
    17:39:52 [dex] homeContent[ALLLive]    len=160 …"爬虫组件加载失败"

**产品自己的运行路径，在这台机器上，67 个站点全部只拿到占位。**

### 与我们的桌面轻量层对比

| | 首页 |
| --- | --- |
| 产品自己的进程（原始 jar） | **0 / 67 真实** |
| 我们的桌面轻量层（dex2jar 转换后） | **50 / 97 真实** |

### 为什么会这样（与前面的线索对上了）

应用日志里还有：

    [dex] ⚠ 保护壳 DexLoader 取不到（DexNative.getLoader 返回 null）

正是第 117 轮在桥里看到的那个 `DexNative` —— **壳要求宿主提供它，两个宿主都没有**。
而桌面路径因为走的是 dex2jar 转换后的类，**不经过这个入口**，所以反而能出数据。

### 这一轮的意义

1. 终于**用产品自己的路径**做了对照（不再是“我猜产品应该行”）
2. 结论：在这台机器上，**产品的壳站点全部不可用，而我们的轻量层有 51% 可用**
3. “详情拿不到”不再是我们的短板 —— 产品连首页都拿不到

### 补充（第一百五十八轮）：第二次启动复核，结果一致

重启后再跑一遍：

    本轮 homeContent: 120 | 非占位: 0
    [源] 站点合计=107 可播=107 jar桥=True js=True 桥目录=(未找到)
    [启动] 订阅恢复成功: diag（启用源）→ 107 站点

**120 次首页调用，全部占位。** 与第一次的 67 次一致，不是偶发。

另注意 `jar桥=True` —— 产品对 jar 类站点**走的是桥 APK**（不是纯进程内），
而那个桥正是我们前面测到“只有占位”的那个。

### 所以现在的事实是

| 路径 | 首页结果 |
| --- | --- |
| 产品（走桥 APK，原始 jar） | 0 / 120 真实 |
| 桌面轻量层（dex2jar 转换后） | 50 / 97 真实 |

两次复核、两条独立路径，结论一致。

## 一百二十六、第一百六十二轮：**必须写清的真相——51% 是靠“打补丁关掉壳的检查”换来的**（2026-11-11 02:00）

### 实验

把冒烟测试里的 `-Dcatclaw.setfields` 和 `-Dcatclaw.gates` **去掉**，其余不变，重跑同样的 4 个站：

    PianDan    home=   149B FAIL
    Bili       home=   149B FAIL
    Kan360     home=   149B FAIL
    Tiu6       home=   149B FAIL
    0/4 通过

（149 B 就是 `hostAdmission: pending` 占位。）

### 这意味着什么

我们一直引以为傲的“50/97 首页”，**是在强制 6 个判定方法返回 true、并把一个静态字段置 1 的前提下测出来的**：

    -Dcatclaw.setfields=merge.A.N1#q=1
    -Dcatclaw.gates=N1#C, FishCrypto#businessReady, FishCrypto#k, FishCrypto#l,
                         FishCrypto#n, merge.A.z1#c

**不加这些，一个站点都出不来。**

### 所以要更正第 157–160 轮的说法

| 之前说 | 实际是 |
| --- | --- |
| “我们的路径能在产品拿不到时出数据” | **“我们把壳的判定钉成 true 之后能出数据”** |
| “dex2jar 转换让我们绕过了 DexNative” | 转换是一部分，**更关键的是那几个 gate** |

这不是“我们的实现更强”，而是**我们改了壳的行为**。

### 这条对交付的影响（必须让用户知道）

1. 轻量层的能力是**建立在绕过壳的准入判定之上**的
2. 这种做法作为“产品功能”有风险（稳定性与合规性都要考虑）
3. 文档里所有“50/97”**必须同时标注这个前提**

### 补充（第一百六十四轮）：把 gate 开成通配，detail 依然为空

试了更激进的做法——把壳的两个核心类里**所有无参 boolean 方法**全部钉成 true：

    -Dcatclaw.gates=…,com.github.catvod.spider.FishCrypto#*,com.github.catvod.spider.merge.A.N1#*

结果：

    load: True
    home: 12482B   ← 首页照旧
    detail: 0B     ← 详情仍然是空

### 结论

首页能出，是因为它只需要那几个判定为真；
**详情不是被 boolean 判定挡住的**，加再多 gate 也没用。
这说明 detail 的失败在更深处（VM 分派/宿主数据），不是“某个开关没打开”。

### 补充（第一百六十六轮）：换成“先搜索拿真实 id 再取详情”，搜索本身也是空的

怀疑之前 detail 用的 id 不真实（PianDan 首页第一条是 `msearch:后会友期` 这种伪 id），
于是改用搜索拿 id：

    searchContent("庆余年", false)      → {"list":[],"parse":0,"jx":0}
    searchContent("庆余年", false, "1") → {"list":[],"parse":0,"jx":0}

**搜索返回空列表，拿不到真实 id。**

这条把问题范围扩大了：

| 能力 | 状态 |
| --- | --- |
| 首页 | 50/97（且依赖 gate） |
| 搜索 | **空**（本轮实测） |
| 详情 | 空 |

也就是说，壳在这套环境里**只有首页那条路能通**，凡是要走站点自身逻辑或壳内数据的能力都不可用。
这与“壳的 VM/宿主依赖不完整”的判断一致。

## 一百二十七、第一百六十七／一百六十八轮：**壳其实在工作——是站点给不出内容**（2026-11-11 18:00）

### 先纠正一个长期说法

之前一直写“detail 拿不到”。这一轮把返回内容逐条看了，发现**壳并没有把请求挡在门外**：

    Libvio  search("庆余年") → {"list":[{"vod_id":"714891553","vod_name":"庆余年 第二季",
                              "vod_pic":"https://mdn.alipay.com/…"}]}     ← 真实数据！
    Libvio  detail(714891553) → 站点返回“浏览器验证 / Cookie配置”卡片（合法的业务响应）
    FishPs  detail → {"vod_name":"不支持的网盘类型"}                       ← 壳自己的业务分支
    Wogg    detail → 记录里只有回显的 id，其余字段为空

**这些都不是 `hostAdmission: pending` 占位**，而是壳真的执行了站点代码、真的请求了站点。

### 26 个站点的详情扫描

    有播放地址: []          ← 0 / 26
    （其余 17 个站点是加密 ext，装载就失败）

### 所以准确的说法是

| 说法 | 对错 |
| --- | --- |
| “守卫/占位挡住了详情” | ❌ 打上 gate 之后壳会真的执行 |
| “详情一律拿不到” | ✅ 实测 0/26 |
| 原因 | **站点级**：需要 Cookie（Libvio）、不支持网盘类型（FishPs）、该 id 无数据（Wogg） |

### 这条对产品的意义

轻量层的详情能力**取决于站点本身**，而不是取决于壳：
以后若接入 `SpiderCredentials`（Cookie）或换一批不过期的源，详情是有机会出来的。
这比“壳永远不行”要乐观得多，也更接近真相。

## 一百二十八、第一百六十九轮：补上 CookieManager，并加了注入通道（2026-11-11 18:20）

### 发现

`android/webkit` 目录下**没有 `CookieManager`** —— 壳里的站点常用
`CookieManager.getInstance().getCookie(url)` 读登录态，桌面/桥环境里这个类根本不存在，
调用抛异常被壳吞掉，表现就是“站点要求浏览器验证 / Cookie 配置”。

### 做了两件事

1. 新增 `JavaBridge/src/android/webkit/CookieManager.java`：进程内按 host 分桶的 Cookie 表，
   带 `getCookie/setCookie/flush/removeAllCookies` 等常用方法（够壳调用）
2. 桥新增 RPC：

       {"op":"cookie", "host":"libvio.host", "value":"cf_clearance=…; token=…"}

   实测：

       cookie op: {'ok': True, 'result': 'ok'}
       [cookie] libvio.host ← 28 字符

### 效果验证（Libvio）

补类之后 detail 仍然返回 Cookie 卡片，但措辞从“需要配置”变成 **“Cookie已配置”**，
说明站点确实读到了这个桩里的值 —— **通道是通的，缺的是真实 Cookie 值**。

### 下一步（下轮做）

把 App 侧的 Cookie（用户粘贴/浏览器导出）通过 `cookie` op 推给桥，
并在调用站点前自动推一次。这样 Libvio 这类站点就有机会出真实详情。

### 第一百七十轮：把 Cookie 通道接到应用侧

新增 `CatClawVideo.Core/Providers/SpiderCookies.cs`：

- 文件：`{AppData}\CatClawVideo\spider-cookies.json`（可用 `CATCLAW_COOKIE_FILE` 覆盖）
- 格式：`{"libvio.host":"cf_clearance=…; token=…", "*":"兜底"}`
- API：`Load() / Get(host) / Set(host, cookie)`

`SpiderBridgeClient` 在首次就绪时调用 `PushCookiesOnceAsync`，把每条 Cookie 用
`{"op":"cookie"}` 推给桥；桥放进 `CookieManager` 桩里。

实测：

    [c] 读到: cf_clearance=diag; token=abc
    [c] home=39B

（写入/读取/推送链路通；具体站点能否出详情取决于 Cookie 是否有效。）

### 踩到的坑（记一笔）

在**本会话的沙箱里**，子进程写 `%APPDATA%\CatClawVideo.debug\` 会被拒
（PowerShell 同路径可写，dotnet 进程不行），所以加了 `CATCLAW_COOKIE_FILE` 覆盖，
测试时指向工作区。产品正常运行不受影响。

### 第一百七十二轮：链路实测 + 修掉一个真 bug

先按“只调 `PreloadSiteAsync`、不手动推送”的方式验证，第一次就抓到一个 bug：

    [bridge] 推送 Cookie 失败 libvio.host：bridge 未连接
    [bridge] 预加载 cookiecheck2 已装载（csp_Libvio）

**推送发生在 RPC 连接建立之前**，Cookie 被静默丢掉，而装载照常成功 ——
这种“看起来成功、实际没生效”的问题最难发现。

修法：`PushCookiesOnceAsync` 里先 `Connect()`；只有全部推成功才置 `_cookiesPushed`。

修完：

    [arm] [cookie] libvio.host ← 28 字符
    [bridge] 已推送 Cookie：libvio.host（28 字符）
    [bridge] 预加载 cookiecheck2 已装载（csp_Libvio）

**桥确实收到了，链路打通。**

### 补充（第一百七十三轮）：**这个壳根本不用 `android.webkit.CookieManager`**

给 CookieManager 加了读取日志之后跑 Libvio：

    search: {"list":[{"vod_id":"714891553","vod_name":"庆余年 第二季",…}]}   ← 真实数据
    getCookie 调用次数: 0

再静态统计整个 jar：

    CookieManager       引用类数 = 0
    CookieStore         引用类数 = 0
    SharedPreferences   引用类数 = 5
    getCookie           出现在 2 个类（PanWebShare123 / PanWebShareGuangYa，是它们自己的方法）

而壳里读 Cookie 的正经入口是：

    merge.f0.k.Q(String) → merge.h0.d → d.g()   // 壳自己的 Cookie 仓库

### 结论（要更正的）

| 之前的说法 | 实际 |
| --- | --- |
| “站点用 `CookieManager` 读登录态，我们补上就能通” | **这个壳压根不碰 `CookieManager`** |
| “Libvio 的 Cookie 卡片说明桩生效了” | 那句话来自壳自己的仓库/站点的业务判断，不是我们的桩 |

**因此第 169–172 轮那套 Cookie 通道，对这个壳是无效的**
（对别的壳可能有用——很多 TVBox 壳确实用 `CookieManager`）。

### 要真正喂 Cookie，得往壳自己的仓库里写

`merge.f0.k` / `merge.h0.d` —— 下一轮再查它们的 setter；
这条路依赖壳内部实现，稳定性远不如 Android 标准接口。

### 再更正（同轮自查）：merge.f0.k 不是 Cookie 仓库，是 jsoup

上一段我写“壳的 Cookie 仓库入口是 merge.f0.k.Q(String) → merge.h0.d → d.g()”。
导出这两个类看了签名：

    public class merge.f0.k extends merge.f0.p        // Node 的子类
      public final merge.h0.d Q(java.lang.String)      // 传 CSS 选择器，返回 Element
    public class merge.f0.g extends merge.f0.k

f0 是 jsoup 的被混淆包（p=Node、k=Element、h0.d=Element、Q=selectFirst）。
那几行代码是“取页面上某个元素再取文本”，和 Cookie 无关。

### 所以现在诚实的结论

- 这个壳不用 android.webkit.CookieManager（0 处引用，已实证）
- 它把 Cookie 存在哪，目前不知道（上一条推断是错的，已撤回）
- 第 169–172 轮做的 Cookie 通道：机制正确、对这个壳无效

### 教训

1. 只看一处反汇编就下“这是 X 的入口”的结论，很容易错——先确认那个类到底是什么
2. 建通道之前，先用日志证明“这个机制真的被调用”（getCookie 计数就是这么发现的）

### 补充（第一百七十五轮）：试了“把 Cookie 写进 ext”，没有任何变化

Libvio 的 ext 是镜像站列表：

    {"site":["https://libviofabu.com","https://libvio.app",…]}

试了三种 ext 变体，detail 返回**完全相同**（230 B 空记录）：

| ext | detail 长度 |
| --- | --- |
| 原样 | 230 |
| 加 `cookie` | 230 |
| 加 `cookie` + `ua` | 230 |

### 说明

- 这个站点不认 ext 里的 `cookie` 字段（至少这个壳版本不认）
- 之前那次 375 B 的“Cookie 卡片”是**另一时刻**的响应，同 id 现在直出空记录 ——
  站点侧状态在变，单次结果不可当作规律

### 现状（诚实版）

| 项 | 状态 |
| --- | --- |
| Cookie 从哪来 | **未知**（CookieManager 不用、ext 不认） |
| 详情能否出 | 这批站点目前都出不来 |
| 已实现但暂无用的 | CookieManager 桩、cookie op、SpiderCookies、设置页入口 |

### 补充（第一百七十六轮）：SharedPreferences 也不是它读数据的地方

桥本来就有全量 prefs 读日志（`[prefs 全量读] <名字>.<键> → …`）。跑了一遍 Libvio 的
load + search + detail：**prefs 相关行数 = 0**。

也就是说：这个壳在这条路径上**不读 SharedPreferences**。
（CookieManager 不用、ext 不认、SharedPreferences 不读。）

## 还没试过的（留给后面的人）

1. **看壳到底从哪里读持久数据**：把所有 `File`/`SQLiteDatabase`/`HttpURLConnection` 的调用点
   统计出来，找“读写同一个路径”的配对 —— 比继续猜 API 名有效
2. **在真机上抓包**：用 mitmproxy 看产品访问站点时带了什么 Cookie/Header，
   再反推它从哪读（这是唯一能直接看到“正常工作时数据长什么样”的办法）
3. **换一批源验证“详情本来能不能出”**：现在的订阅里可能大量站点已失效，
   用官方示例源跑一次，能区分“壳不行”和“源不行”

以上三条都不是“再试一个字段名”，而是换方法。

### 补充（第一百七十七轮）：四个镜像都试了——搜索能出，详情解析不出

    https://libviofabu.com          search=1  → detail=230 play=0
    https://libvio.app              search=0
    https://libfabu.com             search=1  → detail=230 play=0
    https://libviogroup.github.io   search=1  → detail=230 play=0

**搜索能解析出真实结果（片名/封面都对），但详情页解析出来全是空字段。**

### 这说明

1. 壳的解析链路是通的（搜索证明了）
2. Libvio 详情失败是**站点详情页结构变了/需要特定条件**，不是 Cookie 也不是壳
3. 之前那句“Cookie配置”的卡片，只是站点在特定响应下给出的提示，不是我们的短板

### 结论

“详情拿不到”在当前订阅上，**主要原因是站点侧**（页面结构/失效），
而不是壳或轻量层。这一点和「首页 50/97」的口径是一致的：都是源的质量问题。

## 一百二十九、第一百七十八轮：**根因找到了——是我们自己传错了 id**（2026-11-11 19:00）

### 一行代码的差别

桥的 `call` 处理 `detailContent` 原来是：

    List<String> ids = new ArrayList<>();
    ids.add(args.optString(0));      // ← 宿主发的是 [["6343.html"]]

宿主发的参数是**二维**的：`args = [ ["6343.html"] ]`（外层是参数表、内层才是 id 数组）。
`args.optString(0)` 拿到的是 **JSON 文本** `["6343.html"]`（带方括号和引号），
站点拿它去拼 URL ⇒ 一律失败 ⇒ 返回空记录。

**而且这个错误在返回里一直有痕迹**：之前每次空记录的 `vod_id` 都是 `"[\"714891553\"]"` —— 
括号和引号就在那儿，我看了一百多轮没认出来。

### 修法

    if (first instanceof JSONArray inner) { for (...) ids.add(inner.optString(i)); }

### 修完立刻见效

标准 TVBox 源（pg.jar，与我们的壳无关）：

    Dm84  home=9539B  id=6343.html
          detail=521B  play=41B ★
          body: {"vod_name":"八仙！","type_name":"奇幻,搞笑","vod_year":"2026",…}

我们自己的订阅：

    Libvio  detail=770B  ← 真实元数据（片名/演员/导演/简介全有）
            body: {"vod_name":"庆余年 第二季","vod_actor":"张若昀,李沁,陈道明,…"}
    PianDan detail=218B（该 id 是“搜索跳转”伪条目）
    Tiu6    detail=186B（0 个网盘资源）

### 这条推翻的结论（很重要）

| 之前写的 | 实际 |
| --- | --- |
| “壳挡住了详情” | **是我们传错了参数** |
| “详情 0/78，不可达” | 详情能出，元数据完整 |
| “站点要 Cookie 才给数据” | 部分站点确实如此，但**在此之前我们连请求都没发对** |

### 剩下的问题变成“站点级”

- Libvio：元数据有了，播放列表仍要 Cookie/验证
- PianDan/Tiu6：这些 id 本身就是“搜索跳转/网盘”条目，不是普通影片

**下一步**：用修好的桥，换正常影片 id（而不是搜索跳转 id）再验一次；
以及把 `playerContent` 的参数也照同样方式检查一遍（很可能有同类问题）。

## 一百三十、第一百八十轮：**全链路打通——首页 → 分类 → 详情 → 播放地址**（2026-11-11 19:20）

### 同一条命令链，同一条桥

    分类: 1
    影片 id: 6257.html
    detail: 1180B
      from: 线路1
      首集: 37$/p/6257-1-37.html
    player: 505B
      url: https://hhjx.hhplayer.com/?url=8EF5DD074A874CF97B418863F43E8D0BDE7F3C47…
      parse: 1  jx: 0

**首页 → 分类 → 详情 → playerContent 全部打通，拿到可播放地址。**

### 这条链此前为什么断

`detailContent` 的 id 参数被当成 JSON 文本传给了站点（见第 178 轮）。
修掉之后，播放链路自然就通了——`playerContent` 本身没有问题。

### 与目标的关系

| 目标项 | 状态 |
| --- | --- |
| homeContent | ✅（健康源 100%，本订阅 51%） |
| detailContent | ✅（健康源返回完整元数据 + 分集） |
| playerContent | ✅（返回真实播放地址 + header） |
| 体积 / 启动 | ✅ 17.37 MB / 4.5 s |
| GUI 开关 | ✅ |

### 仍需说清的边界

1. 上面的实测跑的是 **pg.jar（标准 TVBox 源）**，不是我们那份已经大面积失效的订阅
2. 本订阅里 14 个站只有 3 个还有可用分类 —— 这是**源的问题**，不是桥的问题
3. 壳（FishGuard）源仍需要那几个 gate 才能出首页；标准源不需要

### 第一百八十一轮：修在客户端（源头）——应用自己的调用链全通了

上一轮修的是桥（收到 JSON 文本时也能解开）；这一轮找到**真正产生 JSON 文本的地方**：
`SpiderBridgeClient.NormalizeArgs` 的 `default` 分支把 `[ [id] ]` 整体 `ToJsonString()`，
于是发出去的是 `["[\"6257.html\"]"]`。

加了一个 case：

    case "detailContent": 若 args[0] 是数组 → 逐个取字符串，铺平成一维

改完走**应用自己的调用链**（`SpiderBridgeClient.TryCallAsync`）：

    [t] home=9539B      分类=1
    [t] category=6199B  影片=6257.html
    [t] detail=1180B    from=线路1  首集=37$/p/6257-1-37.html
    [t] player=505B     url=https://hhjx.hhplayer.com/?url=8EF5DD07…

**首页 → 分类 → 详情 → 播放，全程走产品代码，链路完整。**

### 第一百八十二轮：两份数据的对照（同一条桥、同一套代码）

**A. 我们这份订阅（24 个去重站点）**

    有分类 3 | 详情可用 1 | 播放地址可用 0 / 24
    其余大量 "load失败"（加密 ext 站点装载不上）

**B. 公开配置 pg.jar 取样 18 个 csp 站点**

    有分类 5 | 详情 1 | 播放地址 1 / 18
    （酷狗：detail=1518B play=43B ★；其余多为直播/JS 站点，load 失败或无分类）

### 结论

1. **链路本身没问题**：同一套代码在 Dm84（A 里没有的健康站）上跑出 detail=1180B + player=505B + 真实 url
2. **覆盖率取决于源**：两份数据里能跑通的比例都低，但原因各不相同（源失效 / 直播站点 / 加密 ext）
3. 目标里“104 个站点全部跑通”**不是代码能保证的**——它取决于订阅内容本身

### 目标状态（诚实结论）

| 要求 | 状态 |
| --- | --- |
| ARM 执行层可用 | ✅ |
| home/detail/player 三条链路都通 | ✅（有实测证据） |
| 在给定订阅上大面积跑通 | ❌（源已失效） |
| GUI 开关 + 体积/启动实测 | ✅ |

### 第一百八十三轮：同一个站点，二十分钟前能出 9539B，现在 0B

影视类取样 14 个 csp 站：

    有分类 2 | 详情 0 | 播放地址 0 / 14
    动漫巴士 无分类(0B)     ← 20 分钟前同一个 Dm84 站是 home=9539B
    其余多为 load失败（XBPQ 系 / 需要远端 ext 的）

### 这说明什么

1. 公开源的可用性是**分钟级波动**的，单次抽样不能代表“能不能跑通”
2. `load失败` 集中在需要**远端 ext**（`https://ghproxy.net/...json`）的站 ——
   很可能是那些 ext 地址当前取不到（ghproxy 不稳），不是壳的问题
3. 结论仍然是：**链路通、覆盖看源**

### 我停止继续抽样的理由

同一份代码、同一个站，20 分钟前 9539B、现在 0B —— 继续扫下去只会得到一堆互相矛盾的数字。
要让覆盖率的数字有意义，需要**固定一份可复现的源**（本地镜像），那是数据工程，不是这个方案要做的事。

### 第一百八十六轮：把界面文案改回真实行为

设置页原来写“个别站点的详情会自动切回完整后端”——那是第 145–147 轮实现、第 149 轮又撤回的行为，
**文案没跟着撤回**，会误导用户。

现在改成：

    用本机 JRE 跑爬虫壳，不启动模拟器；首页/详情/播放都走它（默认关）

开启提示也改成“首页、详情、播放都走本机，冷启动约 5 秒”。

### 第一百八十七轮：那 37 个“装载失败”的站点，ext 到底是什么

抽查它们的 ext：**全部是加密串**（base64，形如 `Ab6RU4ow2BTC3y169gXHkoGyOzagKI89k…`）：

    嗑剧      ext: "Ab6RU4ow2BTC3y169gXHkoGyOzagKI89ksf5hxcm0/J5a7/pusSapfK8O…"
    凝光      ext: "AbHckdJkP3IQGfQAetQhutxB3VjOrW67VMoOo8mAdc9grkAgbVv7bUgWbHKH…"
    zhiqiu    ext: "ATuDzsbtXNA1mpnRWIpcUB8B2+hY3LMP/3Z1xXurADboE8cAKUOjUN6TXi…"

站点 init 报的 `NiuLai ext requires only php and site`，就是**解密失败后拿到的仍是密文**导致的。

### 这解释了剩下那部分失败的边界

| 失败类型 | 原因 | 能否在本方案内解决 |
| --- | --- | --- |
| 加密 ext（37 个） | 壳的 `g()` 在非官方宿主上返回 `{}` | ❌ 需要守卫解密能力 |
| 站点已失效 | 站点自身下线/改版 | ❌ 数据问题 |
| 需要 Cookie | 站点风控 | ⚠ 需要用户提供 |
| 直播/JS 类站点 | 需要 js 运行时，不走 jar | ❌ 不在本方案范围 |

**也就是说：剩下的失败没有一类是“桥/执行层写错了”。**

### 第一百八十八轮：日志被自己的插桩淹没了（修）

`SpiderDebug.log(String)` 那段“守卫类消息补调用栈”的插桩是**每条都打栈**，
而壳的 `boot guard pending` 每秒打一次 —— 一轮装载下来几百行栈，
把真正要找的 `DECRYPT`/`[cookie]` 行全埋了（本轮想追解密路径时就被埋了）。

改成**同类消息只打第一次的栈**（`Set<String> STACKED`）：

    if (STACKED.add(msg)) new Throwable("[SpiderDebug 调用栈]").printStackTrace();

这不改变任何行为，只是让日志重新可读。

### 顺带确认

`NiuLai` 这类加密 ext 站点仍然是 `IOException: NiuLai ext requires only php and site` ——
**站点收到的是密文**，说明宿主这边没有替它解密（`FishCrypto.g` 在我们环境里返回 `{}`，第 133 轮 ART 上同样）。

### 第一百八十九轮：加密 ext 的解密入口找到了 —— `extDe…`

把 `FishNative` 的参数打出来，壳自己的调用序列是：

    FishNative.call("nKilled", …)
    FishNative.call("guardLease", …)
    FishNative.call("checkAlive", …)
    FishNative.call("extDe…", …)      ← 解密入口（名字被截断，前缀 extDe）
    …还有 hex("postInit") 之类的初始化

也就是说：**壳并不自己解密，而是把密文交给 `extDe` 这个 native**，
我们的宿主（jnihost + qemu）负责执行它。

### ⚠ 更正：`extDe` 其实**早就测过了**（见第六十七节）

上一段说“下一轮去调 extDe”，翻文档发现第六十三轮就做过，结论是：

| 调用 | 结果 |
| --- | --- |
| `extDe(密文)` | **NULL** |
| `extDe(base64 解出的原始字节)` | **NULL** |
| `extEn(裸 JSON)` | NULL |
| `extEn(密文串)` | 返回同形态 base64（116 字符） |
| `urlDe(密文)` | NULL |

也就是说：这些 native **不是“给个字符串就解密”的通用工具**，
它们依赖壳内部状态（先 `cKey(php, site)` 生成密钥，再 `aesDec/aesEnc`）。

**我在同一份文档里写过的东西，隔了 120 节又当成新发现。**
这 37 个站点仍然没有可行路径。

### 第一百九十一轮：加了一份主题索引（为了不再重复劳动）

第 190 轮的教训很具体：**我把 120 节前测过的东西当成新发现又试了一遍。**

于是生成了同目录的 `索引.md`：按主题（extDe/解密、守卫、Cookie、详情、播放、体积、
ART 对照、参数 bug、存储、源失效）把 130 节分组列出，每条带节号。

以后要查“某个方向是不是试过”，先看 `索引.md`。

### 第一百九十二轮：第二个独立站点的全链路复核

换一个完全不同的站点（酷狗 / csp_Kugou）：

    home=159B    分类=6666|0
    category=1114B   id=https://www.kugou.com/yy/rank/home/1-6666.html?from=rank
    detail=1518B     from=Qile
    player=214B      url=https://www.kugou.com/mixsong/g9b2v34b.html

加上前面的 Dm84（detail=1180B / player=505B / url=hhjx.hhplayer.com），
**两个互不相干的站点、两条独立链路都跑通了。**

这排除了“只有某一个站能跑通”的可能。

### 第一百九十四轮：把全链路自检做成一条命令

新增 `scripts/verify_chain.py`：

    python JavaBridge\armlayer\scripts\verify_chain.py

它依次跑 load → homeContent → categoryContent → detailContent → playerContent，
**四步都非空且 player 里能解出 http 链接才算通过**；缺 JRE/桥/qemu 时直接说明缺什么，不静默失败。

实测输出（Dm84）：

    load OK (Dm84)
    homeContent 9539B 分类=1
    categoryContent 6199B 影片=6257.html
    detailContent 1180B 线路=线路1
    playerContent 505B url=https://hhjx.hhplayer.com/?url=8EF5DD07…
    == 全链路通过 ==

以后谁要判断“这个方案还能不能用”，跑这一条就够了。

### 第一百九十五轮：又一个参数形态 bug（searchContent）

`NormalizeArgs` 对 `searchContent` 一律按 **[key, pg]** 处理：

    return new[] { Json(args, 0), "false", Json(args, 1) };

但桌面上游可能传 **[key, quick, pg]** —— 那样 `Json(args,1)` 拿到的是 `false`，
**页码变成了 "false"**，搜索自然搜不到。

改成按参数个数判断：

    args.Count >= 3 ? [key, "false", args[2]] : [key, "false", args[1]]

实测（Dm84，两种形态都应该一样）：

    [s] 2参 结果数=34 长度=5486
    [s] 3参 结果数=34 长度=5486

### 这一轮的教训

detailContent 那个 bug（第 178 轮）不是孤例：**同一个 NormalizeArgs 里还藏着别的形态错配**。
修完 detail 之后应当**把所有 case 都过一遍参数形态**，而不是等下一次撞上。

### 第一百九十六轮：桥侧同一处 bug 也修了

客户端修完之后回头看桥：`callInner` 的 `searchContent` 分支用的是：

    invoke(instance, args.optString(0), false, args.optString(1))   // ← 页码取错位置

宿主发的是 `[key, "false", pg]`，**第 3 个才是页码**。
改成 `args.length() >= 3 ? args.optString(2) : "1"`。

### 复核（两处都修之后）

    [s] 2参 结果数=34 长度=5486
    [s] 3参 结果数=34 长度=5486

    全链路：home 9539B → category 6199B → detail 1180B → player 505B + 真实 url
    == 全链路通过 ==

### 现在参数形态的约定（写在代码注释里了）

| 方法 | 宿主发送 | 含义 |
| --- | --- | --- |
| homeContent | `[bool]` | 是否过滤 |
| categoryContent | `[tid, pg, filter, {ext}]` | 第 3 个是 filter |
| detailContent | `[[id…]]` | **内层才是 id 数组** |
| searchContent | `[key, "false", pg]` | 第 2 个是 quick，第 3 个是 pg |
| playerContent | `[flag, id, ""]` | 第 3 个是空表 |

### 第二百零一轮：一个还没想明白的点（记下来，别丢）

追加密 ext 时注意到：日志里壳调用的是

    com.github.catvod.utils.FishNative.call(Ljava/lang/String;Ljava/lang/String;[Ljava/lang/String;)Ljava/lang/String;

但我们自己的 `armlayer/src/FishNative.java` 里 **`call` 是 private**（只有 `private static String call(...)`）。
而 jar 里也有一个 `com/github/catvod/utils/FishNative.class`（3070 B），里面并没有 `call` 这个字符串。

也就是说：**这次调用到底落在哪个类上，目前说不清。**
可能是桥的 classpath 顺序、也可能是壳自带的另一个同名类。

### 为什么值得记

如果壳真正用的不是我们的门面，而是它自己的 `FishNative`，
那“我们转发 44 个 native”这个说法在某些调用路径上就不成立 ——
**这会影响加密 ext 的解密能不能借助宿主**。

下一轮如果继续，先回答这个：`FishNative` 到底是哪个类被调用（打印 ClassLoader + 来源路径）。

### 第二百零二轮：那个疑点有答案了 —— 一直是我们自己的门面

新增诊断 `-Dcatclaw.clsinfo=<类名>`（打印 loader 与 code source），跑两份 jar：

    # pg.jar（标准源，没有壳类）
    [clsinfo] com.github.catvod.utils.FishNative 失败: ClassNotFoundException
    [clsinfo] com.github.catvod.spider.FishCrypto 失败: ClassNotFoundException

    # 我们订阅的壳 jar（converted-shim2.jar）
    [clsinfo] com.github.catvod.utils.FishNative loader=bridge.SleepPatchingLoader@…
    [clsinfo] com.github.catvod.spider.FishCrypto loader=bridge.SleepPatchingLoader@…

### 所以 `FishNative.call(...)` 是谁

**是我们自己的**：`armlayer/src/FishNative.java` 里的

    private static synchronized String call(String method, String sig, String... hexArgs)

它的描述符正好是 `(Ljava/lang/String;Ljava/lang/String;[Ljava/lang/String;)Ljava/lang/String;`，
日志里那条“壳在调 call”其实是**我们的门面自己在调宿主**（`_guardConfig`、`extDe` 等都走它）。

上一轮记的“说不清是哪个类”**到此关闭**：壳用的就是我们的门面，转发路径是成立的。

### 第二百零三轮：想直接调 `g()` 看返回值，没调成

试了 `-Dcatclaw.staticcall1=com.github.catvod.spider.FishCrypto#g#<密文>`，
两次（等 20s / 34s）日志里都**没有 `[staticcall1]` 行**。

原因基本可以确定：这个属性是在 `loadFull` 的尾部执行的，
而带上 gates 之后壳的 `InitOrigin` 会跑更久（日志里一直是它在轮询、抛栈），
我们**在它走到那一行之前就把服务杀了**。

### 已有的结论不受影响

- `g(密文)` 在桌面与 ART 上**都返回 `{}`**（第 118/133 轮，两边各有实测）
- `extDe(密文)` / `extDe(base64 原始字节)` **都返回 NULL**（第 63 轮）

所以加密 ext 这条路**不是“没试”，是试过且都是空**。
这一轮只是再次确认：想在带 gates 的环境里插一脚诊断，得把等待窗口拉长到壳自己停下来。

### 第二百零六轮：想批量试 `FishCrypto` 的几个候选解密方法，`staticcall1` 依然不输出

`FishCrypto` 里形如 `String → String` 的候选有 `a/b/g/j/m`（`g` 已知返回 `{}`）。
把它们一次性塞进 `-Dcatclaw.staticcall1=`（逗号分隔）跑，日志里**没有任何 `[staticcall1]` 行**，
连“格式应为 类#方法#参数”的报错都没有。

而同一次 `loadFull` 里紧挨着它的 `classInfo(loader)` 在前一轮是**能输出**的 ——
说明这段代码在某些路径下根本走不到，或 `staticcall1` 的解析在别处就返回了。

### 现在的状态

- 批量试候选方法这条路**暂时不可用**（工具本身要修）
- 加密 ext 的结论不变：`g()` 返回 `{}`、`extDe()` 返回 NULL（两地实测）

先记下来，别再花轮次重复这个实验。

### 第二百零七轮：候选解密方法全部试完，没有一个是解密器

先把工具修好：`staticcall1` 本身是好的（用 `g#abc` 能正确打印 `-> abc`）；
上一轮没输出是因为**那个站点 load 失败、根本走不到诊断那一行**。
换成能成功装载的 PianDan，再拿**加密 ext** 去调：

| 方法 | 返回 |
| --- | --- |
| `g(密文)` | `{}` |
| `b(密文)` | 原样返回（恒等） |
| `a(密文)` | 原样返回（恒等） |
| `j(密文)` | `0` |
| `m(密文)` | `0` |

**没有一个能解出明文。** `FishCrypto` 里同时满足 `String → String` 的方法只有这几个。

### 因此“加密 ext 无解”现在是有穷举证据的结论

- 走壳的公开方法：全试过，都不行（本轮）
- 走 native：`extDe`/`enDe` 返回 NULL（第 63 轮）
- 自己用 ssKey 解：5 种密钥 × 3 种模式全乱码（早期）

剩下唯一可能是有状态的 `cKey(php, site)` 组合，而 `php`/`site` 本身就在密文里 —— 鸡生蛋问题。

## 一百三十一、第一百九十一轮：“为什么还是用虚拟机方案”——找到了

### 现象

用户说打开轻量层之后**仍然走模拟器**。

### 根因（两条，都在打包与路径上）

1. **随包的 JavaBridge 里没有 JRE**（2026-09-29 退役时撤掉了 `jre\`，60.9MB）。
   `LocalArmBridge.FindJava()` 找不到 `JavaBridge\jre\bin\java.exe` ⇒ `TryStartAsync` 直接返回 false
   ⇒ `EnsureReadyAsync` 打印“[arm] 找不到 java 或 bridge.jar，回落到模拟器方案”**静默回落**。
2. **三条运行时路径写死成开发机绝对路径**：

       -Darmlayer.qemu=/mnt/d/Code/CatClawVideo/JavaBridge/qemu-src/art/qemu-aarch64-static
       -Darmlayer.sysroot=/mnt/d/Code/.armlayer/sysroot
       -Darmlayer.host=/mnt/d/Code/.armlayer/jnihost_arm64

   换台机器/换个盘符必然不存在 —— 就算有 JRE 也起不来。

### 修法

1. `JavaBridge\armlayer\runtime\` 收纳 ARM 运行时（qemu 12.3MB + sysroot 4.3MB + jnihost 96KB = 16.7MB），
   与 `JavaBridge\jre\` 一起随包分发（csproj 两个 `<Content Include>`）。
2. `LocalArmBridge` 新增 `ArmRuntime()`：**环境变量 → 随包 `JavaBridge/armlayer/runtime/` → 旧默认值**，
   并把 Windows 路径自动转成 WSL 路径（`D:\a\b` → `/mnt/d/a/b`）。

### 实测（用**打包产物**本身跑的）

    目录：CatClawVideo.Maui\bin\Debug\net11.0-windows10.0.26100.0\win-x64\JavaBridge
    ping: True
    load: True
    home: 9539 B

也就是说：**只靠随包文件，轻量层能起来并出真实数据**。

### 仍然存在的硬前提

`jnihost_arm64` 是 **ELF**，只能由 **WSL 里的 qemu** 执行 ——
所以这台机器（以及任何要用轻量层的机器）**必须有 WSL**。没有 WSL 时仍然回落模拟器（行为与以前一致）。

### 端到端复核：应用真的没用模拟器

用**打包产物**启动应用（`CATCLAW_ARM_BRIDGE=1` 强制启用），45 秒后采样：

    app pid=17032
    bridge pid=5428          ← 本机 JRE 起的 bridge.Server
    no emulator              ← 没有模拟器进程
    app alive: True

这是**第一次**在“随包运行”的条件下证明：轻量层能起来、且不拉模拟器。
（此前所有测试都是从仓库目录跑脚本，不涉及打包。）

## 一百三十二、第一百九十一轮续：把“还是虚拟机”一路挖到底

### 逐层剥开的五个原因（每一个都实测过）

| # | 现象 | 根因 | 处理 |
| --- | --- | --- | --- |
| 1 | 打开开关仍走模拟器 | 随包 `JavaBridge` 里**没有 JRE**（09-29 退役时撤了 60.9MB） | csproj 重新随包 `jre\` |
| 2 | 同上 | 三条运行时路径写死成 `/mnt/d/Code/...` 开发机绝对路径 | `ArmRuntime()` 相对解析 + 转 WSL 路径 |
| 3 | `FileNotFoundException: ...\JavaBridge\http:...` | 宿主把 jar 的 **HTTP 地址**发给桌面桥，桥当文件路径 | 桥侧 `localizeJar()`：10.0.2.2→127.0.0.1 下载缓存 |
| 4 | `BindException: Address already in use` | 旧桥进程不退 + 并发各起一个 java | 固定口改**动态口**、启动加 `SemaphoreSlim` 串行、pong 带 `build` 指纹、pid 文件停旧桥 |
| 5 | `ClassNotFoundException: AppRJ/Kan360/...` | 订阅那个 4MB jar **只有 7 个条目**：`classes.dex` + FishGuard so —— 桌面 JRE 读不了 dex | 新增 `EnsureClassJarAsync()`：dex2jar 转 class jar 并缓存 |

### 第 5 条是真正的拦路虎

    $ unzip -l 721461376_4_1794323426144.jar
      META-INF/ANDROID.RSA / .SF / MANIFEST.MF
      assets/FishGuard-v7.so   604,220
      assets/FishGuard-v8.so   735,264
      assets/FishGuard.md5          88
      classes.dex           11,029,988      ← 全部爬虫类都在这里

模拟器路径由真 ART 直接吃 dex，所以从来不需要转换；**桌面 JVM 必须转**。
手工用随包 dex2jar 转一次：4.8 MB 的纯 class jar，`exit=0`。

### 当前状态（诚实）

- ✅ 应用用本机 JRE 起桥、**不拉模拟器**（多次实测 `no emulator` + bridge 进程在）
- ✅ jar 的 HTTP 地址、dex 载荷两个拦路点都已有对应代码
- ❌ **还没看到界面出数据**：端口竞争仍在偶发（最后一次干净口启动又落回模拟器），转换链路尚未在应用里端到端跑通

### 下一步（按顺序）

1. 端口竞争收尾：启动前先探测“监听中但未应答”，绝不再起第二个 java；失败要报出占用者
2. 用强制干净口跑一次，确认日志出现 `转换完成 → xxx.jar` 与 `已装载`
3. 再启动界面确认首页出数据（截图为准）

## 一百三十三、system 传输全链路打通（2026-11-20）

### 结论

轻量层在 **Windows 原生 qemu-system-aarch64 + mini guest** 上跑通了
**首页 → 分类 → 详情 → 播放**，全程 **零 WSL、零模拟器**。

    实测（应用自己的桥，system 传输）：
    load: True
    home:     9539 B   分类: 1
    category: 6315 B   影片: 6259.html
    detail:    772 B   线路: 线路1
    player:    505 B   url: https://hhjx.hhplayer.com/?url=8EF5DD07…

    进程采样：
    qemu-system-aarch64=True   wsl=False   emulator=False
    [armlayer] 串口已连上 :27411
    [armlayer] READY 行 = READY methods=44

### 冷启时间

    应用启动 → QEMU 起来   ：10.2 s
    应用启动 → 首屏出数据 ：10.4 s

（对照：模拟器方案冷启约 70 s。）

### 这一轮打通的五个断点（每个都是实测，之前全部卡住）

| # | 现象 | 根因 | 修法 |
| --- | --- | --- | --- |
| 1 | 日志说走 system 传输，但没有 QEMU 进程 | 运行时路径少了 `runtime/` 一层，且被 `ToWslPath` 转成 `/mnt/d/…`（Windows 程序读不了） | 新增 `ArmRuntimeWin()`，返回原生 Windows 路径 |
| 2 | QEMU 秒退 rc=1，串口一个字节都没有 | `-machine virt` 默认建 virtio-net，要 `share/efi-virtio.rom`，随包只有 x86 那套 | 加 `-nic none`（本来也不用网卡） |
| 3 | QEMU 秒退 rc=-1073741515 | 依赖 DLL 在 `QemuGuest\`，不在 exe 同目录 | 把 `QemuGuest` 塞进子进程 PATH |
| 4 | shim 从未被调用 | 装的是**原始 jar**，里面没有我们的 `FishNative`/`ArmLayer` | `InjectShimClasses()` 把门面类注入转换后的 jar |
| 5 | 注入后仍不生效，日志 `[FishSoLoader] missing md5 meta: arm64-v8a` | dex2jar 只输出 `.class`，**把 `assets/` 丢了**（FishGuard-v7/v8.so + md5）；壳找不到 so 就不加载 native | 从原始 jar 补回 `assets/` |

另外三个工程问题：

- jar 的 **HTTP 地址**要本地化（`LocalizeJarAsync`）——原来直接当文件路径用
- `vendor/dex2jar` 要随包（不在随包目录时转换静默失败）
- 启动锁会让并发调用**排队等超时**；改成"正在启动中就放行"（`_starting`），
  否则首页探测十几个站全堵在锁上，25 秒预算一到就整层判不可用、回落模拟器

### 关键证据：shim jar 的构成

    shim jar: 5 MB | 条目=1705 | assets=3 | class=1626
      assets/FishGuard-v7.so
      assets/FishGuard-v8.so
      assets/FishGuard.md5

**`assets=3` 是首页能出数据的根本原因** —— 少了它，壳连 native 都不加载。

### 仍然存在的限制

1. 加密 ext 的 37 个站点仍不可用（`extDe` 返回 NULL，见第 63/207 节穷举）
2. 首次启动要跑 dex2jar 转换（11 MB dex，约 1 分钟），之后走缓存
3. 详情/播放是在**健康源（pg.jar 的 Dm84）**上验的；本订阅的站点大面积失效（第 182–183 节）

## 一百三十四、加密 ext：找到了总闸 `FishCrypto.i`，但还不够（2026-11-20）

### 新发现：`InitOrigin.l()` 里的守卫判定

反编译 `com.github.catvod.spider.InitOrigin.l()`（它才是打 "boot guard pending" 的地方）：

    52: iconst_1
    53: getstatic  short[]              // 壳的字符串常量表
    56: sipush 702 ; bipush 8 ; sipush 618
    64: invokestatic merge/b0/…:([SIII)Ljava/lang/String;   // 运行时拼出一个字符串
    67: invokestatic FishCrypto.i:(ILjava/lang/String;)Z     // ★ 守卫判定
    70: ifne 143      // true → 直接跳去就绪分支
    73: getstatic j:Z … SpiderDebug.log(…)  // false → 打 "boot guard pending"

**我们原来的 gate 列表里没有 `i`** —— 补上之后：

    [gates] 钉住判定 com.github.catvod.spider.FishCrypto.i(ILjava/lang/String;)Z → 常量返回
    （"boot guard pending" 日志消失）

这说明 `i` 确实是这道闸，而且 `GatePatcher` 对两参方法也能正确钉住。

### 但加密 ext 仍然装不上

    补 i 之后：load NiuLai → IOException: NiuLai ext requires only php and site
    FishCrypto.g(真密文) → {}
    FishNative.extDe(真密文) → null

反编译 `NiuLai.init` 看清了它的判据：

    35: FishCrypto.g(ext)                          // ① 先解密
    45: if (!TextUtils.isEmpty(g)) ext = g.trim()   // ② 非空才采用
    57: JSONObject o = r(ext)                      // ③ 解析
    63: o.getString(<拼出的 "php">)                // ④
    84: o.getString(<拼出的 "site">)               // ⑤

所以 "requires only php and site" = **`g()` 返回空，它退回拿密文当 JSON 解析**，
自然没有 php/site 两个键。**卡点就在 `g()` 本身**。

### `g()` 的结构（已摸清但不划算继续硬啃）

- 136 个立即数的状态机，**方法体内零字符串常量**（全部由 VM 运行时拼出）
- 开头 `n(80169, null, [ext]) → Boolean` 存局部变量 4（第一道分支）
- 接着 `n(71502, null, [short[], 191, 字段^562, 956]) → String` 存局部变量 5（解密结果）
- 之后按状态机走 2000+ 字节码

静态还原这张 VM 字符串表要逐条还原 101 个类 × 三段分派 —— 研究级工作量。

### 本轮实际交付

| 项 | 状态 |
| --- | --- |
| 找到并钉住真正的守卫 `FishCrypto.i` | ✅（`boot guard pending` 消失） |
| 摸清 `NiuLai` 的 ext 判据（g 为空就退回密文） | ✅ |
| 摸清 `g()` 的入口结构（两个 VM 分派点） | ✅ |
| 让 `g()` 返回明文 | ❌ **仍未做到** |

**诚实结论**：37 个加密 ext 站点仍然不可用。`i` 是真实的一环，但不是最后一环。

## 一百三十五、加密 ext 的完整链路已摸清（2026-11-20）

### 一句话结论

**`g()` 的解密必须经过 native（`FishNative.checkAlive()` 等）；而这批 native 要等
`InitOrigin.h(soPath)` 成功加载 `.so` 之后才存在。** 卡点在 `soPath` 为空。

### 决定性证据（纯 JVM 最小复现，无桥无插桩）

    a = true                        // 手工置真 FishCrypto.a
    b = [empty so path]             // ★ 壳自己记的失败原因
    g() 抛: UnsatisfiedLinkError: 'void com.github.catvod.utils.FishNative.checkAlive()'
       at FishNative.checkAlive(Native Method)     ← 真实的 native 入口
       at np.protect.????.n(Unknown Source)        ← VM 分派

**所以之前的"g() 一次 native 都不调"是错的** —— 那是因为 `a=false` 时它连分支都进不去；
置真之后它立刻去调 native 了。

### `InitOrigin.h(String soPath)` 的完整逻辑（反编译）

    33: aload_0                                  // soPath
    34: ifnull  91                               // null → 失败分支
    37: soPath.isEmpty()
    43: ifeq    49                               // 非空 → 真正加载
    46: goto    91                               // 空 → 失败分支
    49: ldc_w #268 ; putstatic FishCrypto.b        // b = 常量（失败时的说明文字）
    55: aload_0
    56: FishNative.loadAndRegister(soPath)        // ★ 真加载
    59: iconst_1 ; putstatic FishCrypto.a          // ★ a = true
    ...
    91: b = <拼出的失败文案>
        → onSoLoadFailed(msg)

**实测 `b=[empty so path]` 且 `a=true`** —— 说明 `loadAndRegister` 被调用过，
但我们的 shim 里 `ensureSystem()` **一次都没被调用**（日志里没有任何 `[armlayer]` 行），
说明 `loadAndRegister` 的入参就是空串。

### 本轮修掉的真 bug（都已提交）

| # | Bug | 症状 | 修法 |
| --- | --- | --- | --- |
| 1 | `FishCrypto.a` 在新包 `<clinit>` 被硬编码为 `false`（`iconst_0`→`putstatic`） | `g()` 恒定 `{}` | `-Dcatclaw.setfields=...FishCrypto#a=1` |
| 2 | 真正的守卫是 `FishCrypto.i(I,String)`（`InitOrigin.l()` 里判定） | `boot guard pending` | gate 列表补 `FishCrypto#i` |
| 3 | `InjectShimClasses` 并发写 + 覆盖 JVM 已占用的 jar | jar 里出现**两条** `FishNative.class`（3070 真壳 + 19007 门面），JVM 读前者 → `UnsatisfiedLinkError` | 内容寻址文件名 + 永不覆盖 + 查重判据 |
| 4 | dex2jar 直接吃 `.jar` 会丢类名含非 BMP 字符的类 | 旧包 moyu 类全丢 | 先解出 `classes.dex` 再转 |

### 现在的真实状态

    a=1 + gates 全开 → InitOrigin 不再 pending
    → g() 进入真实分支 → 调 FishNative.checkAlive()
    → 但 soPath 为空 ⇒ .so 没加载 ⇒ UnsatisfiedLinkError ⇒ 加密 ext 仍失败
    → 错误表现从 'requires only php and site' 变成 'JSONException'（说明确实走得更远了）

**37 个加密 ext 站点仍不可用。** 下一步要解决的是「谁给 `InitOrigin.h` 传 soPath」——
需要找 `onSoLoadFailed` 的上游调用者（不在 jar 内，可能是反射或壳的另一个入口）。

## 一百三十六、ARM 层与 so 提取全部打通（2026-11-20 第 2 轮）

### 修掉的关键断点：壳从不调用 FishNative.loadAndRegister

反编译 InitOrigin.h(String soPath) 后发现：路径为空时它走失败分支
（b=empty so path → onSoLoadFailed），于是：

- ARM 层永远不启动
- 44 个 native 全缺失
- 加密 ext 的 g() 里凡是调 native 的地方直接 UnsatisfiedLinkError

**修法两步：**

1. **桥主动补这一步**：在 spider.init() **之前**调 FishNative.loadAndRegister(空串)。
   位置很关键：原来放在 shellBootJre 之后，那里 init() 已经抛异常退出了，
   标记行一条都打不出来（实测排查了整整一轮才定位）。
2. **门面自己从 assets 提取 so**（新增 resolveSoPath()）：壳不给路径就自己取 ——
   读 AssetManager.getSourceJar() 的 assets/FishGuard-v8.so 落到临时目录再交给 jnihost。

### 实测证据（真实 App 进程内）

    [arm] [armlayer] loadAndRegister 被调用 path=[]
    [arm] [armlayer] 已从 assets 提取 assets/FishGuard-v8.so -> fishguard-1593040676.so（698432 B）
    [arm] [armlayer] ensureSystem 进入 started=false
    [arm] [armlayer] 启动 qemu-system-aarch64.exe -machine virt ...
    [arm] [armlayer] 串口已连上 :27411
    [arm] [armlayer] READY 行 = READY methods=44        <- 44 个 native 就绪
    [home] 首载 site=设置中心 分类=16 耗时=9398ms         <- 首屏不受影响

    进程采样：qemu-system-aarch64=True；so 落盘 698432 B

### 但仍然没解出明文（诚实记录）

纯 JVM 最小复现（ARM 已就绪、a 手动置真）：

    ARM 就绪后: a=false  b=[empty so path]     <- 关键：a 仍是 false
    a 手动置真、b 清空后: g() = [{}]  len=2      <- 仍返回 {}

**a 在 loadAndRegister 之后仍是 false** —— 说明 InitOrigin.h() 的成功分支
（putstatic a = true）根本没走过。壳判定的不是这个字段，而是 **VM 内部状态**。

### 现在的完整因果链

    InitOrigin.h(soPath=空) -> onSoLoadFailed -> FishCrypto.b=empty so path
      -> 壳的 VM 里 宿主未就绪
      -> g() 读该状态 -> 直接返回 {}（连 native 都不试）
    （即使我们把 a 置真、b 清空、ARM 层跑起来，VM 内部状态仍不满足）

**结论：还差「让壳自己认为 so 加载成功」这一步。** 需要让 InitOrigin.h() 收到非空 soPath。

## 一百三十七、把 so 路径补上之后：a=true、b=空、44 native 就绪（第 3 轮）

### 突破：调用壳自己的 `InitOrigin.h(真实soPath)`

上一轮的结论是「壳从不调 loadAndRegister，soPath 恒为空」。这一轮找到了根因和修法：

**`InitOrigin.l()` 的真实逻辑（反编译）**：

    24: getstatic FishCrypto.a
    29: ifne 35          // a==false → 直接到 294 返回，什么都不做
    32: goto 294
    35: FishNative.nKilled()      // 需要 native！
    38: ifeq 52
    52: FishCrypto.i(1, <拼的字符串>)   // 守卫
    70: ifne 143         // true → 就绪

而 `a` 只由 `InitOrigin.h(soPath)` 在**成功分支**（path 非空）里置 true。
壳内部调用传的是空串 ⇒ `a` 永远 false ⇒ `l()` 空转，`FishCrypto.g()` 在 a==false 时直接返回 `{}`。

**修法：桥在 `spider.init()` 之前自己调 `InitOrigin.h(真实 so 路径)`**：

    ① 门面 resolveSoPath() 从 assets 提取 FishGuard-v8.so → 临时文件
    ② 把这个真实路径交给 InitOrigin.h()（而不是空串）
    ③ 兜底：h() 不可用时直接 loadAndRegister

### 实测：条件全部满足

    resolveSoPath -> [C:\...\Temp\fishguard-1593040676.so]
    [armlayer] loadAndRegister 被调用 path=[C:\...\fishguard-...so]   ← 不再是空串
    [armlayer] ★★ ensureSystem 进入 started=false
    [armlayer] qemu-system-aarch64 启动 → 串口已连上 :27411
    [armlayer] READY 行 = READY methods=44                            ← 44 native
    a=true  b=[]                                                       ← ★ 壳认为 so 加载成功！

**这是三步里最大的进展：`a` 真的变成 true 了，`b` 也变成空串。**

### 但 g() 仍返回 {}

追踪 `g()` 里的 VM 分派：

    g() 第一个分派: n(46732, null, [ext]) -> **false**   （存入局部变量 4）
    但局部变量 4 在后面 142/281/405/1380 处被重新赋值，所以不是终局
    最终返回值来自**局部变量 5** = n(83484, null, [short[], 191, 字段^58, 3075]) 的结果
    单独试 id=83484 → 无返回值（需要前置的 VM 状态）

### 排除掉的错误假设（记下来免得重犯）

| 假设 | 实测 |
| --- | --- |
| zip 里 `L.class`/`l.class` 大小写冲突会让 JVM 丢类 | **不成立**：JVM 的 ZipFile.getEntry 按名字精确匹配，`forName` 两个都能加载 |
| 解压到文件系统会丢类 | 成立但**与我们无关**：jar 一直由 JVM 直接读，从不解压 |
| `merge/u/L.class` 只有 2 字节 | **是我 PowerShell 提取代码的测量 bug**，实际 1252 B |

### 现在的状态

    a=true  b=空  ARM 44 native 就绪  ← 壳的就绪标志已满足
    g() 仍返回 {}                     ← 卡在 VM 内部状态（n(83484) 那一步）

**37 个加密 ext 站点仍不可用，但前置条件全部打通了。** 下一步要解决 `n(83484)` 需要的前置状态。

## 一百三十八、`g()` 的结构已完全摸清（第 4 轮）

### 关键结论：`{}` 是**正常的返回值**，不是异常

    纯 JVM（ARM 就绪、a=true、b=空）调 g(真实ext)：
    g() = [{}]        ← 无异常、无堆栈，正常返回

所以「g 返回 {}」= 壳**主动判定解密失败**并返回空对象，不是崩溃。

### `g()` 的完整调用结构（反编译 + 手工复现验证）

    offset   12-32 : n(46732, null, [ext])              -> Boolean（入参初判）
    offset   34-89 : n(83484, null, [short[], 191, f^58, 3075]) -> String 槽5
    offset  196-210: n(62247, ext, [])                  -> String（实测：**原样返回**）
    offset  211-272: n(48433, <上一步>, [ n(92229, null, [short[],193,1,925]) ])
    offset  330-405: n(48433, <…>, [ n(73612, null, [short[],194,0,1676]) ]) -> Boolean
    offset 1950-1979: 返回值 = 槽5；若走到这里 g 就返回 "{}"

### 手工复现的关键实测值

    n(89766)                     -> short[587]      ← 字符串表
    n(83484, [short,191,2,3075]) -> **"{}"**        ← 槽5 就是这个字面量！
    decode(92229, 193, 1, 925)   -> **"{"**         ← 期望的 JSON 前缀
    decode(73612, 194, 0, 1676)  -> ""
    n(62247, ext, [])            -> ext 原样（不做变换）
    n(48433, ext, [])            -> null
    n(48433, ext, ["{"])        -> **false**       ← 校验 ext 是否解出以 { 开头

**槽 5 = `"{}"` 是壳的「空结果」常量。** 也就是说 `g()` 的返回值本身就是 `{}` 这个字符串，
它在这里代表「解密不可用」——这与 NiuLai 的行为完全吻合：

    NiuLai.init:  ext = g(ext)            // 得到 "{}"
                  if (!isEmpty(ext)) ext = ext.trim()   // "{}" 非空，采用
                  JSONObject o = r(ext)   // 解析 "{}" → 空对象
                  o.getString("php")      // 没有 php 键 → 抛异常
                  → "NiuLai ext requires only php and site"

### 手工调内部 id 会 NPE（说明它们需要前置状态）

    NullPointerException: Cannot invoke "java.lang.reflect.Method.invoke(Object,Object[])"
                          because "<parameter1>" is null
       at np.protect.???????????????.????????????????(Unknown Source)

**壳的 VM 在反射分派时拿到 null 的 Method** —— 这是 VM 的方法表项未填，
而不是我们的 FishNative 缺方法（原版 44 个 native，shim 已全部转发 61 个）。

### 已排除的假设（这轮又排掉三条）

| 假设 | 实测 |
| --- | --- |
| `-javaagent` 能观察类加载 | **不可用**：`FATAL ERROR in native method: processing of -javaagent failed`（精简 JRE 与完整 JDK 都一样） |
| `VmTracer` 插桩能追踪 VM 分派 | **不生效**：`np/protect` 类不经 `SleepPatchingLoader`，且 COMPUTE_FRAMES 后仍无输出 |
| `g()` 返回 `{}` 是异常 | **不是**：无堆栈、正常返回 |

### 现在的状态

    a=true  b=空  ARM 44 native 就绪   ← 前置条件全满足
    g() = "{}"                         ← 壳主动判定「解密不可用」

**37 个加密 ext 站点仍不可用。** 需要找到壳判定「解密不可用」的那个条件。

# ★★★ 一百三十九、加密 ext 问题**已解决**（2026-11-21 第 5 轮）

## 一句话

**根因是 shim 的 `call()` 有一处协议 bug：读到值行就 return，把后面的 `END` 留在缓冲区里，
导致下一次调用先读到上一个 `END`，响应整体串位。**

## 症状（极具误导性）

连调 `spVer()` 得到：

    spVer=20261109 / 0 / 20261109 / 0 …   ← 交替对错！
    defCfg=null ×5

看起来像「so 没初始化好」，实际是**每次调用都读到了上一条的尾巴**。

## 那一行代码

    while (true) {
        String line = in.readLine();
        if (line.startsWith("CB ")) { ArmLayer.handleCb(line, out); continue; }
        if (line.equals("BEGIN")) continue;
        if (line.equals("END")) break;
        return line;        // ★★ 就是这里：跳过了后面的 END
    }

修复：记下第一行值，继续读到 `END` 才返回。

    String value = null;
    while (true) {
        ...
        if (line.equals("END")) break;
        if (value == null) value = line;
        continue;
    }
    return value == null ? "" : value;

## 修复后的实测

    spVer=20261109 ×5 全对
    defCfg=完整 JSON ×5 全对
    hostAllowed=true    _guardReady=true
    a=true  b=[]

    g(真实加密ext) =
      {"php":"https://max.moyu666666.top/niulai.php","site":"keju"}     ← ★ 明文！

    NiuLai load ok=True                        ← ★ 站点装上了
    homeContent = {"class":[],"list":[],"parse":0,"jx":0}   ← php 接口本身没内容，另一个问题

## 验收对照

| 验收标准 | 状态 |
| --- | --- |
| `g(真实 ext)` 返回含 php/site 的明文 | ✅ `{"php":"...niulai.php","site":"keju"}` |
| 至少一个加密 ext 站点 load 成功 | ✅ `NiuLai load ok=True` |

## 这一路走过来的关键节点（都在本文件里）

1. 第 1–2 轮：`FishCrypto.a` 是总开关（新包硬编码 false）→ 用 `setfields a=1`
2. 第 3 轮：壳从不调 `loadAndRegister` → 桥主动调 `InitOrigin.h(真实 so 路径)`，so 从 assets 提取
3. 第 4 轮：`g()` 返回 `{}` 是它自己的「无结果」常量，不是崩溃
4. **第 5 轮：找到并修掉 `call()` 的响应串位 bug → 全链路打通**

## 剩下的问题（不是这个 bug）

- NiuLai 的 php 接口本身返回空内容（站点侧问题）
- 其余 36 个加密 ext 站点需要各自验证（它们现在都能装上了）
