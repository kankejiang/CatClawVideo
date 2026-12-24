using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 低级鼠标钩子：检测左键双击并在命中指定区域时回调（回调切回 UI 线程）。
/// mpv 画面是原生子窗，XAML 的 Tapped / DoubleTapped 收不到，所以双击手势只能从系统层拿。
/// 只在创建它的页面存活期间安装；别处双击一律放行。
/// </summary>
public sealed class DoubleClickHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonDblClk = 0x0203;
    private const int SmCxDoubleClk = 36;
    private const int SmCyDoubleClk = 37;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
    private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private readonly Func<int, int, bool> _hitTest;
    private readonly Action _onDoubleClick;
    private readonly DispatcherQueue _dispatcher;
    private HookProc? _proc;
    private IntPtr _hook;
    private long _lastTick;
    private int _lastX;
    private int _lastY;
    private bool _disposed;

    public DoubleClickHook(Func<int, int, bool> hitTest, DispatcherQueue dispatcher, Action onDoubleClick)
    {
        _hitTest = hitTest;
        _dispatcher = dispatcher;
        _onDoubleClick = onDoubleClick;
        _proc = Proc;
        try
        {
            _hook = SetWindowsHookExW(WhMouseLl, _proc, GetModuleHandle(null), 0);
        }
        catch
        {
            _hook = IntPtr.Zero;
        }
    }

    private IntPtr Proc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _hook != IntPtr.Zero &&
            (wParam == (IntPtr)WmLButtonDown || wParam == (IntPtr)WmLButtonDblClk))
        {
            try
            {
                var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                if (_hitTest(info.X, info.Y))
                {
                    var now = Environment.TickCount64;
                    var cx = Math.Max(2, GetSystemMetrics(SmCxDoubleClk));
                    var cy = Math.Max(2, GetSystemMetrics(SmCyDoubleClk));
                    if (_lastTick != 0 && now - _lastTick <= GetDoubleClickTime() &&
                        Math.Abs(info.X - _lastX) <= cx && Math.Abs(info.Y - _lastY) <= cy)
                    {
                        _lastTick = 0;
                        _dispatcher.TryEnqueue(() => _onDoubleClick());
                    }
                    else
                    {
                        _lastTick = now;
                        _lastX = info.X;
                        _lastY = info.Y;
                    }
                }
            }
            catch
            {
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            try
            {
                UnhookWindowsHookEx(_hook);
            }
            catch
            {
            }
            _hook = IntPtr.Zero;
        }
        _proc = null;
    }
}
