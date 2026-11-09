
import os, sys, zipfile
sys.stdout.reconfigure(encoding="utf-8")
classes = r"D:\Code\.armlayer\classes"
fn = os.path.join(classes, "com", "github", "catvod", "utils", "FishNative.class")
al = os.path.join(classes, "com", "github", "catvod", "utils", "ArmLayer.class")
print("FishNative.class:", os.path.exists(fn), os.path.getsize(fn) if os.path.exists(fn) else 0)
print("ArmLayer.class:", os.path.exists(al), os.path.getsize(al) if os.path.exists(al) else 0)
base = r"D:\Code\.jretest\converted2.jar"
orig = r"D:\Code\.subjar\cur2.jar"
dst = r"D:\Code\.jretest\converted-shim2.jar"
fnb = open(fn, "rb").read(); alb = open(al, "rb").read()
zb = zipfile.ZipFile(base); zo = zipfile.ZipFile(orig)
seen = set(); n = 0
with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED) as zout:
    for it in zb.infolist():
        data = fnb if it.filename == "com/github/catvod/utils/FishNative.class" else zb.read(it.filename)
        zout.writestr(it, data); seen.add(it.filename)
    zout.writestr("com/github/catvod/utils/ArmLayer.class", alb); seen.add("com/github/catvod/utils/ArmLayer.class")
    for it in zo.infolist():
        if it.filename.startswith(("assets/", "META-INF/")) and it.filename not in seen:
            zout.writestr(it, zo.read(it.filename)); n += 1
print("converted-shim2.jar:", os.path.getsize(dst)//1024, "KB, 补 assets", n, "条")
