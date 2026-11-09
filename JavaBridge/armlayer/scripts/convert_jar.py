
import sys, os, subprocess, zipfile, glob
sys.stdout.reconfigure(encoding="utf-8")
jb = r"D:\Code\CatClawVideo\JavaBridge"
work = r"D:\Code\.jretest"
java = os.path.join(jb, "jre", "bin", "java.exe")
os.makedirs(work, exist_ok=True)
src = r"D:\Code\.subjar\cur2.jar"
z = zipfile.ZipFile(src)
os.makedirs(os.path.join(work, "dex2"), exist_ok=True)
dexpath = os.path.join(work, "dex2", "classes.dex")
open(dexpath, "wb").write(z.read("classes.dex"))
print("dex 解出:", os.path.getsize(dexpath))
d2j_cp = ";".join(glob.glob(os.path.join(jb, "vendor", "dex2jar", "*.jar")))
outjar = os.path.join(work, "converted2.jar")
r = subprocess.run([java, "-Xmx2g", "-cp", d2j_cp, "com.googlecode.dex2jar.tools.Dex2jarCmd", "-f", "-o", outjar, dexpath],
                   capture_output=True, text=True, timeout=1800)
print("dex2jar rc:", r.returncode)
if r.stderr.strip(): print("stderr 尾:", r.stderr[-400:])
print("converted2.jar:", os.path.getsize(outjar)//1024, "KB" if os.path.exists(outjar) else "缺")
