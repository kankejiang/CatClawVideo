#!/bin/sh
# ── 等价性探针：同一份脚本、同一份输入，在 qemu-user 与 qemu-system(TCG) 两侧各跑一遍 ──
# 用法：probe.sh "<执行前缀>" <jnihost 路径> <so 路径> <输出目录>
#   user 侧：probe.sh "qemu-aarch64 -L sysroot" ./jnihost_arm64 ./FishGuard-v8.so out
#   guest 侧：probe.sh "" /usr/guest/jnihost_arm64 /usr/guest/FishGuard-v8.so /out
#
# ★ 输入脚本头部先塞 30 行 `R O 1`：jnihost 在 RegisterNatives 与 --init 预准入阶段会反向
#   回调 Java（实测 CB 0 getFilesDir()），cbInvoke 是**阻塞读一行**的。塞够用的应答行，
#   让每一轮回调都拿到同一个答案，回调**次数差异**就不会改变后续 CALL 的相对位置
#   （主循环会跳过 `R ` 开头的迟到应答，所以多余的应答行无害）。
# ★ 计时用 /proc/uptime（10ms 分辨率），两侧同一个时钟源，不用 date +%N：
#   busybox 的 date 不一定支持 %N，混用口径会造出假差值。
set -u
PREFIX="$1"; JH="$2"; SO="$3"; OUT="$4"
mkdir -p "$OUT"

up() { cut -d' ' -f1 /proc/uptime 2>/dev/null || echo 0; }

run() {   # run <标签> <jnihost 额外参数...>；脚本从 stdin 进，stdout 落文件
    tag="$1"; shift
    t0=$(up)
    {
        i=0
        while [ $i -lt 30 ]; do echo "R O 1"; i=$((i+1)); done
        cat "$OUT/$tag.in"
    } | $PREFIX "$JH" "$SO" "$@" > "$OUT/$tag.out" 2>"$OUT/$tag.err"
    t1=$(up)
    echo "$t0 $t1" > "$OUT/$tag.time"
}

# ── 阶段 1：固定输入的一批调用（纯数据入参，覆盖 ext/url/cKey/aes/secText/属性类）──
cat > "$OUT/p1.in" <<'EOF'
LIST
CALL spVer
CALL svN
CALL rPub
CALL ssKey
CALL defCfg
CALL hostStatus
CALL hostAllowed
CALL _guardReady
CALL _kChk 616263
CALL _secText 7b2261223a317d
CALL extEn 616263646566
CALL extEn 7b2275726c223a2268747470733a2f2f612e636f6d2f3f6578743d31227d
CALL urlEn 68747470733a2f2f7777772e62696c6962696c692e636f6d2f
CALL cKey 616263 646566
CALL aesEnc 00112233445566778899aabbccddeeff 0011223344556677 31323334353637383930
CALL _honHonSign 31323334
QUIT
EOF
run p1 --init --allow

# ── 阶段 2：把阶段 1 的 extEn 结果喂回 extDe（真正的解密路径），两侧都取自己那一份 ──
# 取第一条 B 行的 hex 作为输入
bhex=$(grep -a '^B ' "$OUT/p1.out" | head -1 | cut -d' ' -f2)
echo "BHEX ${bhex:-none}" > "$OUT/bhex.txt"
{
  echo "CALL extDe $bhex"
  echo "CALL urlDe $bhex"
  echo "QUIT"
} > "$OUT/p2.in"
run p2 --init --allow

# ── 阶段 3：**同一份密文**在两侧各自解密（这才是「结果一致」的正面判据）──
# 为什么必须有这一段：extEn/urlEn/aesEnc 的输出**本来就不可复现**（AES 每次随机 IV，
# aesEnc 那行还带未初始化栈字节），拿 p1 的 B 行断言「两侧一致」等于拿随机数当指纹。
# 真正的判据是「同一份输入 → 同一份明文」，且明文可以预先知道（"abcdef" = 616263646566）。
# 密文取自 2026-11-12 22:12 那次侧 U 的 extEn("abcdef")，以 hex(ASCII) 形式写死在下面。
FIXED="${5:-}"
if [ -n "$FIXED" ]; then
    {
      echo "CALL extDe $FIXED"
      echo "QUIT"
    } > "$OUT/p3.in"
    run p3 --init --allow
    sed -e 's/0x[0-9a-f]*/HEX/g' "$OUT/p3.out" > "$OUT/p3.norm"
    set -- $(cat "$OUT/p3.time")
    echo "TIME p3 $(awk -v a="$1" -v b="$2" 'BEGIN{printf "%.2f", b-a}') s"
    echo "P3_SHA $(sha1sum "$OUT/p3.norm" | cut -d' ' -f1)"
    echo "P3_PLAIN $(grep -a '^B ' "$OUT/p3.out" | head -1 | cut -d' ' -f2)"
fi

# ── 汇总：耗时 + 指纹（去掉地址类易变字段后取 sha）──
for p in p1 p2; do
    set -- $(cat "$OUT/$p.time")
    dur=$(awk -v a="$1" -v b="$2" 'BEGIN{printf "%.2f", b-a}')
    echo "TIME $p $dur s"
done
# LOADBASE / fnPtr 地址每次运行都会变（ASLR + 不同宿主），归一化后再比。
# ⚠ 用 BRE 写法（`[0-9a-f]*`，不用 `+`/`|`/`(`）：guest 侧只有 busybox sed，
#   它的 -E 不保证有，而 BRE 这套写法 GNU sed 与 busybox sed 都能吃。
#   口径必须两侧一致，否则「两边输出不同」可能只是两边 sed 不同。
sed -e 's/0x[0-9a-f]*/HEX/g' "$OUT/p1.out" > "$OUT/p1.norm"
sed -e 's/0x[0-9a-f]*/HEX/g' "$OUT/p2.out" > "$OUT/p2.norm"
sha1sum "$OUT/p1.norm" "$OUT/p2.norm" | sed "s#  # #" > "$OUT/fingerprint.txt"
cat "$OUT/fingerprint.txt"
echo "READY=$(grep -ac '^READY' "$OUT/p1.out")  CB=$(grep -ac '^CB ' "$OUT/p1.out")  B=$(grep -ac '^B ' "$OUT/p1.out")  S=$(grep -ac '^S ' "$OUT/p1.out")  I=$(grep -ac '^I ' "$OUT/p1.out")  ERR=$(grep -ac '^ERR' "$OUT/p1.out")"
