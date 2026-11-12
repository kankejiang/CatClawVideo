#!/bin/bash
# 等价性对照实验：**同一份 probe.sh、同一份输入**，分别在
#   侧 U：qemu-user（生产基线：qemu-aarch64 -L sysroot jnihost …，只是这次在 Linux 上直跑，
#          不用 WSL，也不经 wsl.exe —— 版本与 qemu-system 同为 10.0.13，唯一变量是 user/system）
#   侧 G：qemu-system-aarch64 TCG mini guest（原生 bionic，无 qemu-user）
# 判据：归一化后的 transcript 一致 + 同一份密文两侧解出同一份明文 + 单次调用耗时 ≤ 基线 ×1.5。
#
# ★ 为什么要「同侧再跑一遍」（U2）：extEn/urlEn/aesEnc 的输出本来就带随机 IV / 未初始化栈，
#   两侧 B 行不一致**不能**直接当成「不等价」。先量出同侧自身的不一致行数当对照，
#   再看跨侧的不一致行数；两者相等才说明差异全部由随机性解释，而不是环境。
set -uo pipefail
cd /root/armmini
KER=vmlinuz-virt
# 2026-11-12 22:12 侧 U 的 extEn("abcdef") 结果（hex of ASCII）；解密应得 616263646566
FIXED=415971367675666f344a7173364d39713874324e666b39764367774272532f75764d5431443242706e506741

echo "########## 侧 U：qemu-user 基线（跑两遍当自身对照）##########"
rm -rf ut/out ut/out_r
sh probe.sh "qemu-aarch64 -L /root/armmini/ut/sysroot" \
   /root/armmini/ut/jnihost_arm64 /root/armmini/ut/FishGuard-v8.so /root/armmini/ut/out "$FIXED" 2>&1 |
    sed 's/^/[U] /'
sh probe.sh "qemu-aarch64 -L /root/armmini/ut/sysroot" \
   /root/armmini/ut/jnihost_arm64 /root/armmini/ut/FishGuard-v8.so /root/armmini/ut/out_r "$FIXED" 2>&1 |
    sed 's/^/[U2]/'
# ⚠ 计数必须走 `diff -u`：默认 diff 格式的差异行是 `< ` / `> ` 开头，
#   用 `^[-+]` 去数会数出 **0**，于是「同侧自身不可复现 = 0 行」这种假对照就这么诞生了
#   （今天真踩了一次，差点把「跨侧 8 行差异」直接判成不等价）。
SELF_DIFF=$(diff -u ut/out/p1.norm ut/out_r/p1.norm | grep -acE '^[-+][^-+]' || true)
echo "[对照] 同一侧、同一输入连跑两遍，p1 自身就有 $SELF_DIFF 行不一致（随机 IV/栈字节）"

echo ""
echo "########## 造 guest initramfs ##########"
rm -rf eq && mkdir -p eq/bin eq/lib eq/dev eq/tmp eq/system/bin eq/system/lib64 eq/usr/guest
cp al/bin/busybox                         eq/bin/busybox
ln -sf /bin/busybox                       eq/bin/sh
cp al/lib/ld-musl-aarch64.so.1            eq/lib/ld-musl-aarch64.so.1
ln -sf ld-musl-aarch64.so.1               eq/lib/libc.musl-aarch64.so.1
cp ut/sysroot/system/bin/linker64         eq/system/bin/linker64
cp ut/sysroot/system/lib64/*.so           eq/system/lib64/
cp ut/jnihost_arm64 ut/FishGuard-v8.so    eq/usr/guest/
cp probe.sh                               eq/usr/guest/probe.sh
echo "$FIXED"                             > eq/usr/guest/fixed.txt
cp guest_init.sh                          eq/init
chmod 755 eq/init eq/usr/guest/probe.sh eq/usr/guest/jnihost_arm64 eq/system/bin/linker64
mknod eq/dev/console c 5 1 2>/dev/null || true
# 两种输入模式必须产出**同一串字节**：树模式是「已对齐 GNU cpio」的基准，
# 清单模式是 Windows 构建位唯一能走的路（那里造不出软链和设备节点）。
# 先比 sha，再用**清单模式**的产物去开机 —— 让 Windows 那条路吃到真实启动判据，
# 而不是只比个哈希就算数。
sha_tree=$(python3 pack_initrd.py --tree eq --print-sha)
python3 gen_manifest.py eq > eq.manifest
echo "[I] 清单里的设备条目（必须 5:1，写错主号打包器会直接拒绝）：$(grep -a '^dev ' eq.manifest | tr '\n' ' ')"
sha_man=$(python3 pack_initrd.py --manifest eq.manifest --print-sha)
if [ "$sha_tree" = "$sha_man" ]; then
    echo "[I] 树模式 / 清单模式产物逐字节相同：$sha_tree"
else
    echo "[I] ❌ 两种模式不一致 tree=$sha_tree manifest=$sha_man"; exit 1
fi
python3 pack_initrd.py --manifest eq.manifest -o eq.cpio.gz \
    --require usr/guest/jnihost_arm64 --require usr/guest/FishGuard-v8.so \
    --require usr/guest/probe.sh --require usr/guest/fixed.txt \
    --require system/bin/linker64 --require system/lib64/libc.so \
    --require system/lib64/libc++.so 2>&1 | sed 's/^/[I] /'
[ -f eq.cpio.gz ] || { echo "打包失败，终止"; exit 1; }

echo ""
echo "########## 侧 G：TCG mini guest 内跑同一探针 ##########"
S=$(date +%s%N)
timeout 240 qemu-system-aarch64 -machine virt -cpu max -m 512 -smp 2 -nographic -no-reboot \
    -kernel "$KER" -initrd eq.cpio.gz \
    -append "console=ttyAMA0 rdinit=/init panic=-1" > guest.log 2>&1
E=$(date +%s%N)
echo "墙钟 $(( (E-S)/1000000 )) ms（含开机 + 三段探针 + 串口回传）  串口 $(wc -c <guest.log)B"
echo "--- 内核/启动异常行 ---"
grep -aiE "panic|Failed to execute|Call trace|error -" guest.log | head -6
echo "--- 标记行 ---"
grep -aE "^G_(UPTIME|PROBE_RC|ID|LINKER|APPLETS|ALL_DONE)" guest.log | cut -c1-160
echo "--- [G] probe 自报 ---"
grep -aE "^TIME |^P3_|^READY=" guest.log

echo ""
echo "########## 比对 ##########"
for p in p1 p2 p3; do
    # 用前缀匹配而不是整行相等：串口会把 LF 变成 CRLF，整行相等会一条都取不到
    awk -v b="G_FILE_BEGIN $p.norm" -v e="G_FILE_END $p.norm" \
        'index($0,b)==1{f=1;next} index($0,e)==1{f=0} f' guest.log | sed 's/\r$//' > "g_$p.norm"
done
for p in p1 p2 p3; do
    nb=$(diff -u "ut/out/$p.norm" "g_$p.norm" 2>/dev/null | grep -acE '^[-+][^-+]' || true)
    # 差异里**不属于 B 行**的条数：B 行是密文/字节数组，本来就带随机 IV；
    # 只要非 B 行差异 = 0，就说明「方法表 + 全部确定性返回值」两侧完全一致。
    nbnonB=$(diff -u "ut/out/$p.norm" "g_$p.norm" 2>/dev/null | grep -aE '^[-+][^-+]' | grep -avc '^[-+]B ' || true)
    echo "=== $p：[U]$(wc -c <ut/out/$p.norm)B vs [G]$(wc -c <g_$p.norm)B，跨侧不一致 $nb 行（其中非 B 行 $nbnonB）==="
    if [ "$nb" = "0" ]; then
        echo "  ✅ 逐字节一致"
    elif [ "$p" = "p1" ]; then
        if [ "$nb" = "$SELF_DIFF" ] && [ "$nbnonB" = "0" ]; then
            echo "  ✅ 不一致行数 == 同侧自身随机行数($SELF_DIFF) 且非 B 行差异为 0：差异全部由 IV/栈字节解释"
        else
            echo "  ❌ 跨侧($nb) ≠ 同侧($SELF_DIFF) 或有非 B 行差异($nbnonB)：存在真差异"
            diff -u "ut/out/p1.norm" "g_p1.norm" | head -20
        fi
    else
        echo "  ❌ 有差异："; diff -u "ut/out/$p.norm" "g_$p.norm" | head -20
    fi
done
echo "=== 明文核对（p3 解出的明文，两侧都必须等于 616263646566 = \"abcdef\"）==="
echo "  [U] $(grep -a '^B ' ut/out/p3.out 2>/dev/null | head -1 | cut -d' ' -f2)"
echo "  [G] $(awk '/^G_FILE_BEGIN p3.norm/{f=1;next}/^G_FILE_END p3.norm/{f=0}f' guest.log | grep -a '^B ' | tr -d '\r' | head -1 | cut -d' ' -f2)"
echo "=== 耗时（两侧都是「jnihost 跑完一遍探针」的 /proc/uptime 差）==="
echo -n "  [U] "
for p in p1 p2 p3; do
    set -- $(cat "ut/out/$p.time" 2>/dev/null || echo 0 0)
    awk -v a="$1" -v b="$2" -v p="$p" 'BEGIN{printf "%s=%.2fs ", p, b-a}'
done
echo ""
echo "  [G] $(grep -aE '^TIME p' guest.log | tr -d '\r' | tr '\n' ' ')"
