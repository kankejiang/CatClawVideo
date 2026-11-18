#!/bin/sh
# guest 的 /init：把 **第二块 pl011 串口**（ttyAMA1）变成宿主↔ARM 层的**常驻** RPC 通道。
#
# 与 guest_serial.sh 的区别：那份是一次性探针（跑完 sysrq-b 关机）；
# 这份是**长驻服务** —— jnihost 挂在 ttyAMA1 上等调用，退出就重启。
#
# 为什么不用 `cat tty | jnihost | cat > tty`：jnihost 退出后 cat 还阻塞在读，
# 整条管道只能等 timeout 收尸（第 2 步实测 RC=143）。改用 shell 的 RDWR fd：
#   exec 3<>/dev/ttyAMA1   ← 同一个 fd 既能读又能写
#   jnihost <&3 >&3        ← stdin/stdout 都挂上去，没有中间进程
B=/bin/busybox
$B mkdir -p /proc /sys /dev /tmp 2>/dev/null
$B mount -t proc proc /proc 2>/dev/null
$B mount -t sysfs sys /sys 2>/dev/null
$B mount -t devtmpfs devtmpfs /dev 2>/dev/null
$B chmod 1777 /tmp 2>/dev/null
# devtmpfs 没给上时自己铺设备节点（bionic 与 FishGuard 都要 urandom；
# 缺它不是报错而是走另一条分支，会污染结论）
$B [ -c /dev/null ]    || $B mknod /dev/null    c 1 3
$B [ -c /dev/zero ]    || $B mknod /dev/zero    c 1 5
$B [ -c /dev/random ]  || $B mknod /dev/random  c 1 8
$B [ -c /dev/urandom ] || $B mknod /dev/urandom c 1 9
$B chmod 666 /dev/null /dev/zero /dev/random /dev/urandom 2>/dev/null
# busybox 按 argv[0] 选 applet：不铺这批软链，脚本里裸写的 cat/head 全是 127
for a in awk cat cut grep head ln ls mkdir mount sed sh stty tail tr wc; do
    $B ln -sf /bin/busybox "/bin/$a" 2>/dev/null
done
$B stty -F /dev/ttyAMA1 921600 raw -echo 2>/dev/null
echo "RPC_GUEST_READY uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA0 2>&1
# RDWR fd：同一条 fd 读也写，无需中间 cat
exec 3<>/dev/ttyAMA1 || { echo "RPC_GUEST_FAIL open ttyAMA1" > /dev/ttyAMA0; exec $B sh; }
ROUND=0
while : ; do
    ROUND=$((ROUND + 1))
    echo "RPC_GUEST_LAUNCH round=$ROUND uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA0 2>&1
    /usr/guest/jnihost_arm64 /usr/guest/FishGuard-v8.so --init --allow <&3 >&3 2>/tmp/jh.err
    RC=$?
    echo "RPC_GUEST_EXIT round=$ROUND rc=$RC" > /dev/ttyAMA0 2>&1
    $B head -c 400 /tmp/jh.err > /dev/ttyAMA0 2>&1
    $B sleep 1
done
