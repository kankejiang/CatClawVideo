#!/bin/sh
# guest 的 /init：只干一件事——在**原生 aarch64 + bionic**（无 qemu-user、无 WSL）下
# 跑同一份等价性探针，把结果整块打到串口，然后 sysrq-b 让 qemu 退出。
# 标记行（G_*）是给宿主切片用的，别改名字。
BUSY=/bin/busybox
$BUSY mkdir -p /proc /sys /dev /tmp /out
$BUSY mount -t proc proc /proc 2>/dev/null
$BUSY mount -t sysfs sys /sys 2>/dev/null
$BUSY mount -t devtmpfs devtmpfs /dev 2>/dev/null
$BUSY chmod 1777 /tmp
echo "G_UPTIME_START $($BUSY cut -d' ' -f1 /proc/uptime)"
echo "G_DEVS=$($BUSY ls /dev 2>/dev/null | $BUSY tr '\n' ',')"
# devtmpfs 没给上就得自己 mknod：bionic 与 FishGuard 都要 /dev/urandom 取随机数，
# 缺它不是报错而是**走另一条分支**（退化 RNG），那会污染等价性结论。
# 号是固定的：null=1,3 zero=1,5 random=1,8 urandom=1,9（别写错，错过就是一份假差异）
$BUSY [ -c /dev/null ]    || $BUSY mknod /dev/null    c 1 3
$BUSY [ -c /dev/zero ]    || $BUSY mknod /dev/zero    c 1 5
$BUSY [ -c /dev/random ]  || $BUSY mknod /dev/random  c 1 8
$BUSY [ -c /dev/urandom ] || $BUSY mknod /dev/urandom c 1 9
$BUSY chmod 666 /dev/null /dev/zero /dev/random /dev/urandom
echo "G_NODE_FIXUP=$($BUSY ls -l /dev 2>/dev/null | $BUSY tr '\n' ';' | $BUSY cut -c1-400)"
echo "G_LINKER=$($BUSY head -c 4 /system/bin/linker64 | $BUSY od -An -tx1 | $BUSY tr -d ' ')"
echo "G_ID=$($BUSY uname -sm)"
# ★ busybox 靠 **argv[0]** 选 applet：光有 /bin/busybox 时，脚本里裸写的 `grep`/`cut`/
#   `sed`/`awk`/`sha1sum` 在 guest 里全是 command not found，探针会**静默**产出空文件
#   （今天第一次跑就是这样：jnihost 明明跑通了，串口却什么都比不出来，差点误判成不等价）。
#   Alpine 自己的 initramfs 也是这么铺 applet 的。
for a in awk cat cut grep head ln ls mkdir mount sed sha1sum sync tr wc; do
    $BUSY ln -sf /bin/busybox "/bin/$a" 2>/dev/null
done
echo "G_APPLETS=$($BUSY ls /bin | $BUSY tr '\n' ',')"

sh /usr/guest/probe.sh "" /usr/guest/jnihost_arm64 /usr/guest/FishGuard-v8.so /out \
   "$($BUSY cat /usr/guest/fixed.txt 2>/dev/null)" >/dev/console 2>&1
rc=$?
echo "G_PROBE_RC=$rc"
for f in fingerprint.txt bhex.txt p1.err p2.err p1.time p2.time p3.time; do
    echo "G_FILE_BEGIN $f"
    $BUSY cat /out/$f 2>/dev/null
    echo "G_FILE_END $f"
done
for f in p1.norm p2.norm p3.norm; do
    echo "G_FILE_BEGIN $f"
    $BUSY cat /out/$f 2>/dev/null
    echo "G_FILE_END $f"
done
echo "G_UPTIME_END $($BUSY cut -d' ' -f1 /proc/uptime)"
echo "G_ALL_DONE"
$BUSY sync
$BUSY echo 1 > /proc/sys/kernel/sysrq 2>/dev/null
$BUSY echo b > /proc/sysrq-trigger 2>/dev/null
echo "G_HALT_FAILED"
