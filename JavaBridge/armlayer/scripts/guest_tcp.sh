#!/bin/sh
# guest /init（TCP 版）：insmod 两个 virtio 模块 → 配 slirp 网络 → 主动回连宿主 10.0.2.2。
# 为什么走 TCP：hvc0 的 termios 是**空操作**（stty 返回 0 但 icanon/echo 仍在，实测），
# 二进制 RPC 会被行规范与控制字符解释搅坏；pl011 能用但实测 204ms/次、0.07MB/s。
# TCP 没有 tty 语义，且与 x86 线「guest 以 10.0.2.2 回连宿主」的既有约定一致。
B=/bin/busybox
$B mkdir -p /proc /sys /dev /tmp /usr/guest /lib/modules /etc 2>/dev/null
$B mount -t proc proc /proc 2>/dev/null
$B mount -t sysfs sys /sys 2>/dev/null
$B mount -t devtmpfs devtmpfs /dev 2>/dev/null
$B chmod 1777 /tmp 2>/dev/null
for a in awk cat chmod cut grep head insmod ip ln ls lsmod mkdir mount nc rm sed sha256sum sh sleep stty tr wc; do
    $B ln -sf /bin/busybox "/bin/$a" 2>/dev/null
done
$B [ -c /dev/null ]    || $B mknod /dev/null    c 1 3
$B [ -c /dev/urandom ] || $B mknod /dev/urandom c 1 9
$B chmod 666 /dev/null /dev/urandom 2>/dev/null
# 看门狗：实验不许把 VM 挂死（前两轮都因为失败分支 exec sh 而挂住）
( $B sleep 90; $B echo 1 > /proc/sys/kernel/sysrq; $B echo b > /proc/sysrq-trigger ) &

$B insmod /lib/modules/virtio_mmio.ko 2>/tmp/i1.err; echo "T_INSMOD_MMIO=$? $($B head -c 80 /tmp/i1.err)" > /dev/ttyAMA0
$B insmod /lib/modules/failover.ko 2>/dev/null; $B insmod /lib/modules/net_failover.ko 2>/dev/null; $B insmod /lib/modules/virtio_net.ko  2>/tmp/i2.err; echo "T_INSMOD_NET=$? $($B head -c 80 /tmp/i2.err)" > /dev/ttyAMA0
i=0; while [ ! -d /sys/class/net/eth0 ] && [ $i -lt 50 ]; do $B sleep 0.1; i=$((i+1)); done
echo "T_ETH0=$([ -d /sys/class/net/eth0 ] && echo yes || echo no) wait=$i" > /dev/ttyAMA0
$B ip link set lo up 2>/dev/null
$B ip link set eth0 up 2>/dev/null
$B ip addr add 10.0.2.15/24 dev eth0 2>/dev/null
$B ip route add default via 10.0.2.2 dev eth0 2>/dev/null
echo "T_ADDR=$($B ip -o addr show dev eth0 2>/dev/null | $B tr '\n' ';')" > /dev/ttyAMA0
echo "T_ROUTE=$($B ip route 2>/dev/null | $B tr '\n' ';')" > /dev/ttyAMA0
echo "T_MODULES=$($B lsmod | $B tr '\n' ';')" > /dev/ttyAMA0
echo "T_CONNECT_START uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA0
# 宿主可能还没起监听，重试几次；-e 的程序必须带 shebang 且可执行
n=0
while [ $n -lt 10 ]; do
    $B nc 10.0.2.2 27420 -e /usr/guest/rpc_tcp.sh
    rc=$?
    echo "T_NC_EXIT rc=$rc try=$n uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA0
    [ $rc -eq 0 ] && break
    n=$((n + 1)); $B sleep 1
done
$B echo 1 > /proc/sys/kernel/sysrq 2>/dev/null; $B echo b > /proc/sysrq-trigger 2>/dev/null
