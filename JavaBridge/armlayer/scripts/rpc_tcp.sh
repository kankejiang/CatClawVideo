#!/bin/sh
# guest 侧 RPC 循环（TCP 版）：由 `nc -e` 拉起，socket 就是 stdin/stdout。
# 与串口版同一套协议，便于把「传输」这一个变量单独比出来。
B=/bin/busybox
up() { $B cut -d' ' -f1 /proc/uptime; }
echo "T_GUEST_READY dev=tcp uptime=$(up)"
while IFS= read -r line; do
    set -- $line
    case "$1" in
        PING) echo "PONG" ;;
        PUTSO)
            name=$2; want=$3
            t0=$(up)
            $B head -c "$want" > "/usr/guest/$name" 2>/tmp/put.err
            rc=$?
            sz=$($B wc -c < "/usr/guest/$name" 2>/dev/null)
            sha=$($B sha256sum "/usr/guest/$name" 2>/dev/null | $B cut -d' ' -f1)
            t1=$(up)
            $B chmod 755 "/usr/guest/$name" 2>/dev/null
            echo "PUTSO_OK $name rc=$rc want=$want bytes=$sz sha=$sha dt=$($B awk -v a="$t0" -v b="$t1" 'BEGIN{printf "%.2f", b-a}')"
            ;;
        RUNJH)
            # exec：socket 直接成为 jnihost 的 stdin/stdout，没有中间进程
            exec /usr/guest/jnihost_arm64 "/usr/guest/$2" --init --allow 2>/tmp/jh.err
            ;;
        *) echo "T_UNKNOWN [$line]" ;;
    esac
done
