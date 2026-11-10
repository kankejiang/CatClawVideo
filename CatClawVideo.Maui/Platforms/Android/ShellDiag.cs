using System;
using System.IO;
using System.Threading.Tasks;
using Android.Content;
using Android.Util;
using Java.Lang;
using Java.Lang.Reflect;

namespace CatClawVideo.Maui;

/// <summary>
/// 壳状态诊断（仅在 files/shell.jar 存在时运行）。
///
/// <para>用途：回答一个至今没有答案的问题 —— <b>在真正的 App 进程里，壳的守卫判定
/// FishCrypto.i(int,String) 是不是 true？</b>
/// 桌面轻量层、官方桥 APK、裸 ART 进程内三条路都拿到 false，
/// 而产品在日常使用中"看起来是好的"，所以需要在本体进程里实测一次。</para>
///
/// <para>触发方式：把 jar 放进应用私有目录（debug 包可用 run-as 推送）后启动应用即可，
/// 结果写 logcat（tag=CLAWDIAG）。没有界面变化，不影响正常功能。</para>
/// </summary>
internal static class ShellDiag
{
    private const string Tag = "CLAWDIAG";

    public static void RunIfJarPresent(Context ctx)
    {
        Task.Run(() =>
        {
            try
            {
                var jar = new Java.IO.File(ctx.FilesDir, "shell.jar");
                if (!jar.Exists() || jar.Length() < 1_000_000)
                {
                    // 没有就自己下载（诊断用固定地址，仅本机/模拟器可达时有效）
                    try
                    {
                        Log.Error(Tag, "下载 jar …");
                        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(120) };
                        var bytes = http.GetByteArrayAsync("http://10.0.2.2:18791/shell.jar").GetAwaiter().GetResult();
                        System.IO.File.WriteAllBytes(jar.AbsolutePath, bytes);
                        Log.Error(Tag, "下载完成 " + bytes.Length + "B");
                    }
                    catch (System.Exception ex) { Log.Error(Tag, "下载失败: " + ex.Message); return; }
                }
                // dex 不允许从"可写"的路径装载（ART 的安全检查），先把文件置只读，
                // 优化产物放到 code cache 目录。
                try { jar.SetReadOnly(); } catch { }
                var opt = new Java.IO.File(ctx.CodeCacheDir, "diagdex");
                opt.Mkdirs();
                var loader = new global::Dalvik.SystemInterop.DexClassLoader(jar.AbsolutePath, opt.AbsolutePath, null, ctx.ClassLoader);

                var init = loader.LoadClass("com.github.catvod.spider.Init");
                Log.Error(Tag, "找到 Init");
                try
                {
                    var m = init.GetMethod("init", Java.Lang.Class.FromType(typeof(Context)));
                    m.Invoke(null, new Java.Lang.Object[] { ctx });
                    Log.Error(Tag, "Init.init OK");
                }
                catch (Throwable t) { Log.Error(Tag, "Init.init FAIL: " + t); }

                var fc = loader.LoadClass("com.github.catvod.spider.FishCrypto");
                try
                {
                    var m = fc.GetMethod("i", Java.Lang.Integer.Type, Java.Lang.Class.FromType(typeof(Java.Lang.String)));
                    var v = m.Invoke(null, new Java.Lang.Object[] { new Integer(1), new Java.Lang.String("") });
                    Log.Error(Tag, "i(1,\"\") = " + (v ?? "null"));
                }
                catch (Throwable t) { Log.Error(Tag, "i() EX: " + t); }
                try
                {
                    var f = fc.GetField("a");
                    Log.Error(Tag, "a = " + (f.Get(null) ?? "null"));
                }
                catch (Throwable t) { Log.Error(Tag, "a EX: " + t); }

                try
                {
                    var n1 = loader.LoadClass("com.github.catvod.spider.merge.A.N1");
                    foreach (var name in new[] { "E", "L" })
                    {
                        try
                        {
                            var m = n1.GetMethod(name);
                            Log.Error(Tag, name + "() = " + (m.Invoke(null, System.Array.Empty<Java.Lang.Object>()) ?? "null"));
                        }
                        catch (Throwable t) { Log.Error(Tag, name + "() EX: " + t); }
                    }
                }
                catch (Throwable t) { Log.Error(Tag, "N1 EX: " + t); }

                Log.Error(Tag, "DONE");
            }
            catch (Throwable t) { Log.Error(Tag, "fatal: " + t); }
            catch (System.Exception t) { Log.Error(Tag, "fatal: " + t); }
        });
    }
}
