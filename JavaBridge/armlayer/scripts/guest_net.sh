#!/bin/sh
# guest 侧网络探针：在**没有任何 WSL** 的全系统模拟里，用 slirp 用户态网络回连宿主。
# 这是第 3 步「宿主↔guest 通道」的最小可行性判据：ARM guest 能不能主动连上宿主端口。
# 编号规则照 x86 线那条 PROVENANCE：guest 以 10.0.2.2 找宿主。
B=/bin/busybox
$B mkdir -p /proc /sys /dev /etc /tmp
$B mount -t proc proc /proc 2>/dev/null
$B mount -t sysfs sys /sys 2>/dev/null
$B mount -t devtmpfs devtmpfs /dev 2>/dev/null
$B [ -c /dev/urandom ] || $B mknod /dev/urandom c 1 9
echo "N_ID=$($B uname -sm)"
echo "N_IFACES=$($B ls /sys/class/net 2>/dev/null | $B tr '\n' ',')"
$B ip link set lo up 2>/dev/null
$B ip link set eth0 up 2>/dev/null
$B ip addr add 10.0.2.15/24 dev eth0 2>/dev/null
$B ip route add default via 10.0.2.2 dev eth0 2>/dev/null
echo "N_ADDR=$($B ip -o addr show dev eth0 2>/dev/null | $B tr '\n' ';')"
echo "N_ROUTE=$($B ip route 2>/dev/null | $B tr '\n' ';')"
echo "nameserver 10.0.2.3" > /etc/resolv.conf
# 1) ICMP 到宿主网关
echo "N_PING=$($B ping -c 2 -W 3 10.0.2.2 2>&1 | $B grep -a 'packets transmission' | $B tr -d '\n')"
# 2) DNS（slirp 在 10.0.2.3 提供）
echo "N_DNS=$($B nslookup www.baidu.com 10.0.2.3 2>&1 | $B tail -3 | $B tr '\n' ';' | $B cut -c1-160)"
# 3) TCP 主动回连宿主上的监听口，把这句话送出去
MSG="HELLO_FROM_AARCH64_TCG_GUEST uptime=$($B cut -d' ' -f1 /proc/uptime)"
$B echo "$MSG" | $B nc -w 5 10.0.2.2 27399 >/dev/null 2>&1
echo "N_TCP_RC=$? msg=$MSG"
# 4) ARM 侧真东西能不能在联网状态下跑起来：jnihost 起一次，看 READY
t0=$($B cut -d' ' -f1 /proc/uptime)
$B echo "QUIT" | /usr/guest/jnihost_arm64 /usr/guest/FishGuard-v8.so --init --allow 2>/dev/null | $B head -2
t1=$($B cut -d' ' -f1 /proc/uptime)
echo "N_JNIHOST_UPTIME $t0 -> $t1"
echo "N_DONE uptime=$t1"
$B sync
$B echo 1 > /proc/sys/kernel/sysrq 2>/dev/null
$B echo b > /proc/sysrq-trigger 2>/dev/null
echo "N_HALT_FAILED"
