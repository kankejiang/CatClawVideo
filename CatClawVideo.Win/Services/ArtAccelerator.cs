using System.Runtime.InteropServices;

namespace CatClawVideo.Win.Services;

/// <summary>
/// ART guest 的虚拟化加速方式。
/// <para>WHPX 有硬件加速时优先使用；不可用时由宿主自动回退到 TCG 软件模拟。</para>
/// </summary>
internal enum ArtAcceleratorKind
{
    Whpx,
    Tcg,
}

/// <summary>
/// 探测 Windows Hypervisor Platform（WHPX）是否可用。
/// <para>只读查询 WinHvPlatform.dll 的 WHvGetCapability(HypervisorPresent)；
/// 探测失败/系统不支持时按不可用处理，让上层安全回退 TCG。</para>
/// </summary>
internal static class ArtAcceleratorProbe
{
    private const int WHvCapabilityCodeHypervisorPresent = 0;
    private const int CapabilityBufferSize = 64;

    [DllImport("WinHvPlatform.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int WHvGetCapability(
        int capabilityCode,
        IntPtr capabilityBuffer,
        uint capabilityBufferSize,
        out uint writtenSizeInBytes);

    public static bool IsWhpxAvailable()
    {
        try
        {
            var buffer = Marshal.AllocHGlobal(CapabilityBufferSize);
            try
            {
                var hr = WHvGetCapability(
                    WHvCapabilityCodeHypervisorPresent,
                    buffer,
                    CapabilityBufferSize,
                    out var written);
                if (hr != 0 || written < sizeof(int))
                {
                    return false;
                }
                return Marshal.ReadInt32(buffer) != 0;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }
}
