#!/usr/bin/env python3
"""
为 armlayer 的 guest 准备网络能力。

背景：FishGuard 加固壳（Wogg/云集/云岫/文才/凝光… 那一族）在初始化时要访问
defCfg() 里给的 goUrl / help 做版本与准入检查：

    {"ver":20261109,
     "goUrl":"https://6800.kstore.vip/go_version.json",
     "help":["https://6800.kstore.vip/d.json"], ...}

没有网络时 hostApply() 恒返回 0、hostStatus() 恒为 null，解壳流程走不完，
表现就是所有 FishGuard 站点 detailContent 的 vod_play_url 为空、放不了。

本脚本做三件事：
  1. 下载 Alpine virt 内核（带 virtio 支持）
  2. 下载并解出 virtio_net / net_failover / failover 三个模块
     （Alpine 把这些编成模块，不在内核里；不 insmod 的话 PCI 上能看到
      [1af4:1000] 但 sysfs 里永远没有 eth0）
  3. 把模块塞进 initrd，并在 /init 里插入配网段

用法：
    python setup_guest_network.py
然后重新生成 runtime jar / 启动应用即可。

依赖：能访问 mirrors.aliyun.com（比 dl-cdn.alpinelinux.org 快很多）。
"""
import gzip
import io
import os
import sys
import tarfile
import urllib.request

sys.stdout.reconfigure(encoding='utf-8')

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
RUNTIME = os.path.join(ROOT, 'JavaBridge', 'armlayer', 'runtime')
WORK = os.path.join(ROOT, '.tmp', 'guest-net')

# Alpine v3.21 / aarch64。注意内核和模块必须同版本，否则 vermagic 对不上。
ALPINE_VER = 'v3.21'
MIRROR = 'https://mirrors.aliyun.com/alpine'
KERNEL_PKG_VER = '6.12.120-r0'

NET_SETUP_MARKER = '# ── guest 配网（setup_guest_network.py 注入）'

NET_SETUP = '''
# ── guest 配网（setup_guest_network.py 注入）
#    壳要访问 goUrl/help，没网就一直 hostApply=0 / hostStatus=null。
#    Alpine 把 virtio_net 编成模块，必须按依赖顺序 insmod。
$B mkdir -p /etc 2>/dev/null
$B insmod /usr/guest/failover.ko > /dev/ttyAMA0 2>&1
$B insmod /usr/guest/net_failover.ko > /dev/ttyAMA0 2>&1
$B insmod /usr/guest/virtio_net.ko > /dev/ttyAMA0 2>&1
$B sleep 1
$B ifconfig -a > /dev/ttyAMA0 2>&1
# qemu -netdev user 的固定约定：guest=10.0.2.15，网关=10.0.2.2，DNS=10.0.2.3
$B ifconfig eth0 10.0.2.15 netmask 255.255.255.0 up > /dev/ttyAMA0 2>&1
$B route add default gw 10.0.2.2 > /dev/ttyAMA0 2>&1
echo "nameserver 10.0.2.3" > /etc/resolv.conf 2>/dev/null
HOSTS="127.0.0.1 localhost
103.236.77.97 6800.kstore.vip
172.67.210.130 tc-new.z.wiki
104.21.77.170 tc-new.z.wiki"
echo "$HOSTS" > /etc/hosts 2>/dev/null
# bionic 读的是 /system/etc/hosts，不是 /etc/hosts
$B mkdir -p /system/etc 2>/dev/null
echo "$HOSTS" > /system/etc/hosts 2>/dev/null
$B ping -c 1 -W 2 10.0.2.2 > /dev/ttyAMA0 2>&1
echo "NET_READY eth0=10.0.2.15" > /dev/ttyAMA0 2>&1
'''


def fetch(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        print(f'  已有 {os.path.basename(dest)}')
        return dest
    print(f'  下载 {url}')
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    urllib.request.urlretrieve(url, dest)
    print(f'    {os.path.getsize(dest) // 1024} KB')
    return dest


def extract_from_apk(apk, wanted, dest_dir):
    """从 Alpine apk（tar.gz）里提取指定后缀的文件。"""
    out = []
    with tarfile.open(apk, 'r:gz') as t:
        for m in t.getmembers():
            if not m.isfile():
                continue
            base = os.path.basename(m.name)
            if not any(w in m.name for w in wanted):
                continue
            data = t.extractfile(m).read()
            p = os.path.join(dest_dir, base)
            with open(p, 'wb') as f:
                f.write(data)
            if base.endswith('.gz'):
                raw = gzip.decompress(data)
                kp = p[:-3]
                with open(kp, 'wb') as f:
                    f.write(raw)
                out.append(kp)
                print(f'    {base} -> {os.path.basename(kp)} ({len(raw)}B)')
            else:
                out.append(p)
    return out


def read_cpio(path):
    data = open(path, 'rb').read()
    off = 0
    entries = []
    while off + 110 <= len(data):
        if data[off:off + 6] not in (b'070701', b'070702'):
            break
        raw = [int(data[off + 6 + i * 8: off + 6 + (i + 1) * 8], 16) for i in range(13)]
        namesize, filesize = raw[11], raw[6]
        name_off = off + 110
        name = data[name_off:name_off + namesize - 1].decode('utf-8', 'replace')
        data_off = (name_off + namesize + 3) & ~3
        content = data[data_off:data_off + filesize]
        entries.append({'hdr': raw, 'name': name, 'content': content, 'ino': raw[0]})
        off = (data_off + filesize + 3) & ~3
        if name == 'TRAILER!!!':
            break
    return entries


def write_cpio(entries, out_gz):
    maxino = max(e['ino'] for e in entries)

    def make(name, content, mode=0o100755):
        nonlocal maxino
        maxino += 1
        hdr = [maxino, mode, 0, 0, 1, 0, len(content), 0, 0, 0, 0, len(name) + 1, 0]
        return {'hdr': hdr, 'name': name, 'content': content, 'ino': maxino}

    out = io.BytesIO()
    for e in entries:
        name = e['name'].encode('utf-8')
        namesize = len(name) + 1
        content = e['content']
        hdr = list(e['hdr'])
        hdr[11] = namesize
        hdr[6] = len(content)
        out.write(b'070701' + ''.join(f'{v:08x}' for v in hdr).encode('ascii'))
        out.write(name + b'\x00')
        pad = (110 + namesize) % 4
        if pad:
            out.write(b'\x00' * (4 - pad))
        out.write(content)
        pad = len(content) % 4
        if pad:
            out.write(b'\x00' * (4 - pad))
    cpio = out.getvalue()
    with gzip.open(out_gz, 'wb', compresslevel=9) as f:
        f.write(cpio)
    print(f'  写出 {out_gz} ({os.path.getsize(out_gz) // 1024} KB)')
    return make


def main():
    os.makedirs(WORK, exist_ok=True)
    print('== 1. 取内核 + 模块包 ==')
    apk = os.path.join(WORK, f'linux-virt-{KERNEL_PKG_VER}.apk')
    fetch(f'{MIRROR}/{ALPINE_VER}/main/aarch64/linux-virt-{KERNEL_PKG_VER}.apk', apk)

    print('== 2. 解出内核与网络模块 ==')
    files = extract_from_apk(apk, ['boot/vmlinuz-virt', 'virtio_net.ko', 'net_failover.ko', 'failover.ko'], WORK)
    kernel = os.path.join(WORK, 'vmlinuz-virt')
    modules = [f for f in files if f.endswith('.ko')]
    if not os.path.exists(kernel) or len(modules) < 3:
        print('!! 内核或模块不全：', files)
        return 1

    print('== 3. 装内核 ==')
    dst_kernel = os.path.join(RUNTIME, 'vmlinuz-virt')
    if os.path.exists(dst_kernel) and not os.path.exists(dst_kernel + '.bak-orig'):
        os.replace(dst_kernel, dst_kernel + '.bak-orig')
        print('  已备份原内核')
    with open(kernel, 'rb') as src, open(dst_kernel, 'wb') as dst:
        dst.write(src.read())
    print(f'  {dst_kernel} ({os.path.getsize(dst_kernel) // 1024} KB)')

    print('== 4. 模块塞进 initrd + 注入配网脚本 ==')
    # 找一份未注入过的 cpio 作为基底；runtime 里的那个可能是上一次注入过的
    base_cpio = os.path.join(ROOT, '.tmp', 'initrd_check', 'initrd.cpio')
    if not os.path.exists(base_cpio):
        print(f'!! 缺基底 cpio：{base_cpio}')
        print('   先解开现有的 arm_rpc.cpio.gz 到该路径')
        return 1
    entries = read_cpio(base_cpio)

    for e in entries:
        if e['name'] == 'init':
            text = e['content'].decode('utf-8')
            if NET_SETUP_MARKER in text:
                print('  init 已含配网段，跳过')
                break
            if 'ROUND=0' not in text:
                print('!! init 里没找到 ROUND=0 锚点')
                return 1
            text = text.replace('ROUND=0', NET_SETUP + '\nROUND=0', 1)
            e['content'] = text.encode('utf-8')
            e['hdr'][6] = len(e['content'])
            print('  init 已注入配网段')
            break

    trailer = entries[-1]
    body = entries[:-1]
    exist = {e['name'] for e in body}
    maxino = max(e['ino'] for e in body)

    def append(name, path, mode=0o100755):
        nonlocal maxino
        content = open(path, 'rb').read()
        maxino += 1
        hdr = [maxino, mode, 0, 0, 1, 0, len(content), 0, 0, 0, 0, len(name) + 1, 0]
        body.append({'hdr': hdr, 'name': name, 'content': content, 'ino': maxino})
        print(f'  + {name} ({len(content)}B)')

    for mod in modules:
        name = 'usr/guest/' + os.path.basename(mod)
        if name not in exist:
            append(name, mod)

    out_gz = os.path.join(RUNTIME, 'arm_rpc.cpio.gz')
    body.append(trailer)
    write_cpio(body, out_gz)
    print('完成。')
    return 0


if __name__ == '__main__':
    sys.exit(main())
