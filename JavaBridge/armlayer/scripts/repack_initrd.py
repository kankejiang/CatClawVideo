import sys, io, gzip, os, struct

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf-8')

SRC = r'.tmp\initrd_check\initrd.cpio'
NEW_JNIHOST = r'.tmp\jnihost_arm64_new'
OUT_CPIO = r'.tmp\initrd_check\initrd_new.cpio'
OUT_GZ = r'.tmp\initrd_check\arm_rpc_new.cpio.gz'

data = open(SRC, 'rb').read()

# 解析 newc cpio，保留所有元数据
entries = []
off = 0
while off + 110 <= len(data):
    magic = data[off:off+6]
    if magic not in (b'070701', b'070702'):
        break
    raw = [int(data[off+6+i*8:off+6+(i+1)*8], 16) for i in range(13)]
    namesize = raw[11]
    filesize = raw[6]
    name_off = off + 110
    name = data[name_off:name_off+namesize-1].decode('utf-8', 'replace')
    data_off = (name_off + namesize + 3) & ~3
    content = data[data_off:data_off+filesize]
    entries.append({'hdr': raw, 'name': name, 'content': content})
    off = (data_off + filesize + 3) & ~3
    if name == 'TRAILER!!!':
        break

print('解析条目:', len(entries))
replaced = 0
for e in entries:
    if e['name'] == 'usr/guest/jnihost_arm64':
        new = open(NEW_JNIHOST, 'rb').read()
        print(f"  替换 {e['name']}: {len(e['content'])} -> {len(new)} 字节")
        e['content'] = new
        e['hdr'][6] = len(new)   # filesize
        replaced += 1
if replaced == 0:
    print('！没找到 jnihost_arm64')
    sys.exit(1)

# 重新生成 newc cpio
out = io.BytesIO()
unaligned = 0
for e in entries:
    name = e['name'].encode('utf-8')
    namesize = len(name) + 1
    content = e['content']
    hdr = list(e['hdr'])
    hdr[11] = namesize
    hdr[6] = len(content)
    fields = ''.join(f'{v:08x}' for v in hdr)
    out.write(b'070701' + fields.encode('ascii'))
    out.write(name + b'\x00')
    # 头 + 名字 对齐到 4
    pad = (110 + namesize) % 4
    if pad:
        out.write(b'\x00' * (4 - pad))
    out.write(content)
    pad = len(content) % 4
    if pad:
        out.write(b'\x00' * (4 - pad))

cpio_bytes = out.getvalue()
open(OUT_CPIO, 'wb').write(cpio_bytes)

with gzip.open(OUT_GZ, 'wb', compresslevel=9) as f:
    f.write(cpio_bytes)

print('新 cpio:', len(cpio_bytes), '字节')
print('新 gz  :', os.path.getsize(OUT_GZ), '字节')
