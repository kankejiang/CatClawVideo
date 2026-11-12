#!/bin/sh
# guest 侧：**用第二块 pl011 串口当宿主↔ARM 层的 RPC 通道**，然后直接把 jnihost 接上去。
# 为什么选串口而不是 slirp：Alpine virt 内核里 virtio_net / virtio_mmio 都是 **.ko**
# （modules.builtin 里查不到），走网卡要多背模块 + 一个 160KB 的 efi-virtio.rom；
# 而 pl011 是内建驱动 —— 上面那次开机 ttyAMA0 已经能用，就是证据。
# 通道两端：宿主 `-serial tcp:127.0.0.1:27400,server=on,wait=off` ↔ guest /dev/ttyAMA1。
B=/bin/busybox
$B mkdir -p /proc /sys /dev /tmp
$B mount -t proc proc /proc 2>/dev/null
$B mount -t sysfs sys /sys 2>/dev/null
$B mount -t devtmpfs devtmpfs /dev 2>/dev/null
$B [ -c /dev/urandom ] || $B mknod /dev/urandom c 1 9
echo "S_ID=$($B uname -sm)"
echo "S_TTYS=$($B ls /dev 2>/dev/null | $B grep -a ttyAMA | $B tr '\n' ',')"
echo "S_MODULES=$($B lsmod 2>/dev/null | $B wc -l)（0 也行：说明一个模块都没加载就能有网卡以外的全部能力）"
# busybox 靠 argv[0] 选 applet：不铺这批软链，管道里的 `cat`/`head` 一律 127。
# （上面那条桥曾经就是因为 `$B` 写在单引号里没被外层展开、子 shell 里 B 又没定义，
#   退化成裸 `cat` → 127 → 桥静默不干活，只有 RC 说话。）
for a in awk cat cut grep head ln ls mkdir mount sed sh stty tail tr wc; do
    $B ln -sf /bin/busybox "/bin/$a" 2>/dev/null
done
$B stty -F /dev/ttyAMA1 921600 raw -echo 2>/dev/null
$B echo "S_STTY_RC=$?"
# 先打一行握手，确认宿主收得到（单向）
$B echo "S_HELLO uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA1 2>&1
$B echo "S_WRITE_RC=$?"
# 读一行，确认反向也通（宿主在等我们读）
GOT=$($B head -1 /dev/ttyAMA1 2>/dev/null)
$B echo "S_GOT=[$GOT]" > /dev/ttyAMA1 2>&1
# === 真桥：宿主 ← ttyAMA1 ← jnihost.stdout，jnihost.stdin ← ttyAMA1 ← 宿主 ===
$B echo "S_BRIDGE uptime=$($B cut -d' ' -f1 /proc/uptime)" > /dev/ttyAMA1
$B timeout 14 sh -c '/bin/busybox cat /dev/ttyAMA1 | /bin/busybox tee /tmp/in.log | /usr/guest/jnihost_arm64 /usr/guest/FishGuard-v8.so --init --allow 2>/tmp/jh.err | /bin/busybox cat > /dev/ttyAMA1'
$B echo "S_BRIDGE_RC=$? uptime=$($B cut -d" " -f1 /proc/uptime)" > /dev/ttyAMA1
# 现场落串口（ttyAMA0），不回宿主：避免诊断信息本身把 RPC 通道搅乱
$B echo "S_IN_BYTES=$($B wc -c < /tmp/in.log 2>/dev/null) 行数=$($B wc -l < /tmp/in.log 2>/dev/null)"
$B echo "S_IN_BEGIN"; $B head -40 /tmp/in.log 2>/dev/null; $B echo "S_IN_END"
$B echo "S_JH_ERR_BEGIN"; $B head -30 /tmp/jh.err 2>/dev/null; $B echo "S_JH_ERR_END"
$B sync
$B echo 1 > /proc/sys/kernel/sysrq 2>/dev/null
$B echo b > /proc/sysrq-trigger 2>/dev/null
echo "S_HALT_FAILED"
