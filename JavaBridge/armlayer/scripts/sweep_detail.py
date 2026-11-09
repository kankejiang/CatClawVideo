
import json, os, subprocess, sys, time
sys.stdout.reconfigure(encoding="utf-8")
sub = json.load(open(r"D:\Code\.sub_raw.json", encoding="utf-8"))
sites = []
seen = set()
for s in sub.get("sites") or []:
    api = str(s.get("api") or "")
    cls = api[4:] if api.startswith("csp_") else api
    if not cls or cls in seen: continue
    seen.add(cls)
    sites.append((cls, str(s.get("name") or "")[:12], str(s.get("ext") or "")))
print("站点数:", len(sites), flush=True)
jb = r"D:\Code\CatClawVideo\JavaBridge"; work = r"D:\Code\.jretest"
java = os.path.join(jb, "jre", "bin", "java.exe")
deps = ["org-json.jar","gson.jar","okhttp3.jar","okio.jar","kotlin-stdlib.jar","asm-9.5.jar"]
cp = ";".join([os.path.join(jb, "vendor", "deps", f) for f in deps] + [os.path.join(jb, "bridge.jar")])
JAR = r"D:\Code\.jretest\converted-shim2.jar"
env = dict(os.environ); env["bridge.keepStdio"] = "1"
p = subprocess.Popen([java,
    "-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1",
    "-Dcatclaw.gates=com.github.catvod.spider.merge.A.N1#C,com.github.catvod.spider.FishCrypto#businessReady,com.github.catvod.spider.FishCrypto#k,com.github.catvod.spider.FishCrypto#l,com.github.catvod.spider.FishCrypto#n",
    "-Darmlayer.qemu=/mnt/d/Code/CatClawVideo/JavaBridge/qemu-src/art/qemu-aarch64-static",
    "-Darmlayer.sysroot=/mnt/d/Code/.armlayer/sysroot",
    "-Darmlayer.host=/mnt/d/Code/.armlayer/jnihost_arm64",
    f"-Ddata.dir={work}\\d500", "-cp", cp, "bridge.Server"],
    cwd=work, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
    text=True, encoding="utf-8", errors="replace", env=env)
def rpc(o, wait=18):
    p.stdin.write(json.dumps(o)+"\n"); p.stdin.flush(); time.sleep(wait)
    try: return json.loads((p.stdout.readline() or "{}").strip())
    except Exception: return {}
time.sleep(5)
rows = []
for i, (cls, name, ext) in enumerate(sites):
    site = cls.lower()
    ld = rpc({"id":10+i*3,"op":"load","site":site,"className":cls,"ext":ext,"jars":[JAR]}, 10)
    if not ld.get("ok"):
        rows.append((cls, "LOAD_FAIL", 0)); continue
    home = rpc({"id":11+i*3,"op":"call","site":site,"method":"homeContent","args":[False]}, 14).get("result") or ""
    vid = None
    try:
        lst = json.loads(home).get("list") or []
        if lst: vid = lst[0].get("vod_id")
    except Exception: pass
    if not vid:
        rows.append((cls, "NO_LIST", len(home))); continue
    det = rpc({"id":12+i*3,"op":"call","site":site,"method":"detailContent","args":[[vid]]}, 22).get("result") or ""
    play = ""
    try:
        play = (json.loads(det).get("list") or [{}])[0].get("vod_play_url") or ""
    except Exception: pass
    real = "http" in play or "magnet:" in play or "push://" in play
    kind = "DETAIL_OK" if real else ("DETAIL_ECHO" if play else ("DETAIL_MSG" if det and len(det) > 60 else "DETAIL_EMPTY"))
    rows.append((cls, kind, len(det)))
    if play: print(f"  ★ {cls} detail={len(det)}B play={len(play)}B", flush=True)
p.kill()
import collections
c = collections.Counter(r[1] for r in rows)
print("\n==== 汇总 ====")
print(dict(c))
ok = [r[0] for r in rows if r[1] == "DETAIL_OK"]
print("有播放地址的站点:", ok)
json.dump(rows, open(r"D:\Code\.jretest\detail_sweep.json","w",encoding="utf-8"), ensure_ascii=False)
