using System.Runtime.InteropServices;

namespace CatClawVideo.Win.Services;

internal static class Native
{
    private const string Dll = "catclaw_core.dll";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr catclaw_create([MarshalAs(UnmanagedType.LPUTF8Str)] string? root);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr catclaw_call(
        IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string args);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void catclaw_free_string(IntPtr ptr);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void catclaw_destroy(IntPtr handle);
}
