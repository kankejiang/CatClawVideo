#!/bin/sh
# guest /init：验证「站点 jar 里解出来的 arm64 .so 怎么进 guest」这条生产必答题。
#
# 为什么必须验：rpc.manifest 那种把 FishGuard-v8.so 烤进 initrd 的做法只对探针成立 ——
# 生产上 .so 是运行时按每个 jar 解出来的（任意 arm64 so 的动态集合），initrd 不可能预先装下。
# 这里走**已有的第二块串口**投递，不引入网卡/模块/第二块盘。
#
# 协议（宿主 → guest，行式）：
#   PING                      → PONG
#   PUTSO <name> <b64字节数>   → 随后若干行 base64，直到 ENDSO
#                             → PUTSO_OK <name> <原始字节数> <sha256> <耗时s>
#   RUNJH <name>              → exec jnihost（把 fd3 直接交给它，之后宿主说 jnihost 行协议）
B=/bin/busybox
$B mkdir -p /proc /sys /dev /tmp /usr/guest 2>/dev/null
$B mount -t proc proc /proc 2>/dev/null
$B mount -t sysfs sys /sys 2>/dev/null
$B mount -t devtmpfs devtmpfs /dev 2>/dev/null
$B chmod 1777 /tmp 2>/dev/null
$B [ -c /dev/null ]    || $B mknod /dev/null    c 1 3
$B [ -c /dev/zero ]    || $B mknod /dev/zero    c 1 5
$B [ -c /dev/random ]  || $B mknod /dev/random  c 1 8
$B [ -c /dev/urandom ] || $B mknod /dev/urandom c 1 9
$B chmod 666 /dev/null /dev/zero /dev/random /dev/urandom 2>/dev/null
for a in awk base64 cat chmod cut grep head ln ls mkdir mount rm sed sha256sum sh sleep stty tr wc; do
    $B ln -sf /bin/busybox "/bin/$a" 2>/dev/null
done
$B stty -F /dev/ttyAMA1 921600 raw -echo 2>/dev/null
up() { $B cut -d' ' -f1 /proc/uptime; }
exec 3<>/dev/ttyAMA1 || { echo "BULK_FAIL open ttyAMA1" > /dev/ttyAMA0; exec $B sh; }
# 握手必须打在 **fd3（RPC 通道）** 上：ttyAMA0 是 QEMU 的 stdio 控制台，宿主 socket 收不到
echo "BULK_GUEST_READY uptime=$(up)" >&3
echo "BULK_GUEST_READY uptime=$(up)" > /dev/ttyAMA0 2>&1

while IFS= read -r line <&3; do
    set -- $line
    case "$1" in
        PING)
            echo "PONG" >&3
            ;;
        PUTSO)
            name=$2; want=$3
            t0=$(up)
            # ★ 长度前缀 + **裸二进制** + head -c，不用 base64 逐行喂：
            #   shell 的 `read -r line <&3` 是**逐字节 read syscall**（为了不越过换行），
            #   1MB 就是 100 万次 syscall，在 TCG 下慢到不可用 —— 第一版就是这么卡死的
            #   （宿主 sendall 超时）。head -c 按块读，且省掉 base64 的 33% 膨胀。
            #   ⚠ 宿主必须发完这 want 个字节就**停下等回执**：head 可能多读进自己的缓冲，
            #   只有「在飞字节为 0」时才不会吃掉后续协议行。
            $B head -c "$want" <&3 > "/usr/guest/$name" 2>/tmp/put.err
            rc=$?
            sz=$($B wc -c < "/usr/guest/$name" 2>/dev/null)
            sha=$($B sha256sum "/usr/guest/$name" 2>/dev/null | $B cut -d' ' -f1)
            t1=$(up)
            $B chmod 755 "/usr/guest/$name" 2>/dev/null
            echo "PUTSO_OK $name rc=$rc want=$want bytes=$sz sha=$sha dt=$($B awk -v a="$t0" -v b="$t1" 'BEGIN{printf "%.2f", b-a}')" >&3
            echo "BULK_PUTSO name=$name rc=$rc bytes=$sz want=$want" > /dev/ttyAMA0 2>&1
            $B head -c 200 /tmp/put.err > /dev/ttyAMA0 2>&1
            ;;
        RUNJH)
            echo "BULK_RUNJH $2 uptime=$(up)" > /dev/ttyAMA0 2>&1
            # exec：把 fd3 直接交给 jnihost，没有中间 cat（那条管道会卡在 read，实测 RC=143）
            exec /usr/guest/jnihost_arm64 "/usr/guest/$2" --init --allow <&3 >&3 2>/tmp/jh.err
            ;;
        *)
            echo "BULK_UNKNOWN [$line]" >&3
            ;;
    esac
done
echo "BULK_LOOP_EXIT uptime=$(up)" > /dev/ttyAMA0 2>&1
