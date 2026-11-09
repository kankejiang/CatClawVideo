
import urllib.request, hashlib, sys, os
sys.stdout.reconfigure(encoding="utf-8")
URL = "https://qiniu.gongxueyun.com/upload/2624916/2026-11-09/training_record/654477805_4_1794197377422.jar"
EXPECT = "c91563ada7c35b4f33bd81c50c96eab5"
out = r"D:\Code\.subjar\cur2.jar"
try:
    req = urllib.request.Request(URL, headers={"User-Agent": "okhttp/3.12.13"})
    with urllib.request.urlopen(req, timeout=120) as r:
        data = r.read()
    print("下载:", len(data), "字节")
    h = hashlib.md5(data).hexdigest()
    print("md5:", h, " 期望:", EXPECT, " 一致:", h == EXPECT)
    open(out, "wb").write(data)
    import zipfile
    z = zipfile.ZipFile(out)
    print("条目:", z.namelist()[:8])
    info = z.getinfo("classes.dex")
    print("classes.dex:", info.file_size, "字节")
except Exception as e:
    print("失败:", type(e).__name__, str(e)[:160])
