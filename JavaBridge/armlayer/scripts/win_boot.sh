#!/bin/bash
# 在 **Windows 宿主**上启动 aarch64 TCG mini guest：把第 1/2 步只在 Linux 上量过的数字
# 在真正的交付目标机上复量一遍。
# 用的三件全是打包路径的产物：随包 QemuGuest 的 DLL（PATH 提供）、从官方安装包解出的
# qemu-system-aarch64.exe（与随包 x86_64 同一构建 11.1.0-12130）、Windows 本机造的 initrd。
#
# 计时口径：宿主侧只量「进程起 → qemu 退出」的墙钟（`first byte` 那种切分在管道里必然失真，
# 不要假装有）；内核→进用户态→探针各自多久，用 guest 自报的 /proc/uptime（G_UPTIME_*）看，
# 那是宿主无关的数，Linux 与 Windows 两边可以直接对。
set -u
cd /d/Code/CatClawVideo/.zwork/armmini
QG=/d/Code/CatClawVideo/CatClawVideo.Maui/QemuGuest
export PATH="$QG:$PATH"
Q=./wq/qemu-system-aarch64.exe
N=${1:-3}
for r in $(seq 1 "$N"); do
    s=$(date +%s%N)
    "$Q" -machine virt -cpu max -m 512 -smp 2 -nographic -no-reboot \
        -kernel vmlinuz-virt -initrd arm_win.cpio.gz \
        -append "console=ttyAMA0 rdinit=/init panic=-1" > "win_$r.log" 2>&1
    rc=$?
    e=$(date +%s%N)
    echo "第 $r 遍：qemu 退出码 $rc，宿主墙钟 $(( (e - s) / 1000000 )) ms"
    echo "        $(grep -aE '^G_(UPTIME_START|UPTIME_END|PROBE_RC|ID)' "win_$r.log" | tr '\n' ' ')"
    echo "        $(grep -aE '^TIME p|^P3_PLAIN|^P3_SHA' "win_$r.log" | tr '\n' ' ')"
done
echo "=== 内核与串口 ==="
grep -a -m1 "Linux version" "win_1.log" | cut -c1-100
grep -a "^G_APPLETS" "win_1.log" | cut -c1-60
echo "=== 与 Linux 侧那份 transcript 是否仍逐字节相同（去掉地址后）==="
awk '/^G_FILE_BEGIN p3.norm/{f=1;next}/^G_FILE_END p3.norm/{f=0}f' "win_1.log" | tr -d '\r' > win_p3.norm
# 对照对象是 **qemu-user 生产基线**那一份（ut/out/p3.norm），不是 Linux guest 那份
scp -q root@10.0.0.108:/root/armmini/ut/out/p3.norm base_p3.norm 2>/dev/null
if diff -u base_p3.norm win_p3.norm > p3_win.diff 2>&1; then
    echo "  ✅ p3（同一份密文→明文）Windows guest 与 Linux qemu-user 基线逐字节相同"
else
    echo "  ❌ 有差异："; head -12 p3_win.diff
fi
echo "=== gzip 容器差异记账：Windows 造的 .gz 解包后必须与 Linux 那份同一 sha ==="
gunzip -c arm_win.cpio.gz > arm_win.cpio
echo "  gz=$(wc -c < arm_win.cpio.gz)B  解包=$(wc -c < arm_win.cpio)B"
echo "  sha=$(sha256sum arm_win.cpio | cut -d' ' -f1)"
echo "  Linux 侧同清单：gz=2930942B sha=b0d117b0466e39880d9f1cdaae4a1800d626fae5fc610ef8ba7cec80d4ddc525"
