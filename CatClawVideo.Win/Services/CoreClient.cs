using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

public sealed class CoreException : Exception
{
    public CoreException(string message) : base(message) { }
}

/// <summary>Rust 核心的唯一入口。所有方法走 catclaw_call，JSON 收发。</summary>
public sealed class CoreClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private IntPtr _handle;

    public CoreClient()
    {
        _handle = Native.catclaw_create(null);
        if (_handle == IntPtr.Zero)
        {
            throw new CoreException("Rust 核心初始化失败（catclaw_core.dll 是否存在？）");
        }
    }

    public JsonElement Call(string method, JsonObject? args = null)
    {
        if (_handle == IntPtr.Zero)
        {
            throw new CoreException("核心已释放");
        }
        var payload = args?.ToJsonString() ?? "{}";
        var ptr = Native.catclaw_call(_handle, method, payload);
        if (ptr == IntPtr.Zero)
        {
            throw new CoreException("核心返回空指针");
        }
        try
        {
            var text = Marshal.PtrToStringUTF8(ptr) ?? "";
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                var message = root.TryGetProperty("error", out var err)
                    && err.TryGetProperty("message", out var msg)
                    ? msg.GetString()
                    : "核心调用失败";
                throw new CoreException(message ?? "核心调用失败");
            }
            return root.GetProperty("data").Clone();
        }
        finally
        {
            Native.catclaw_free_string(ptr);
        }
    }

    public T Call<T>(string method, JsonObject? args = null)
    {
        var data = Call(method, args);
        var json = data.GetRawText();
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
               ?? throw new CoreException("核心响应反序列化失败");
    }

    /// <summary>网络/解析类调用放到线程池，避免卡 UI。</summary>
    public Task<T> CallAsync<T>(string method, JsonObject? args = null)
        => Task.Run(() => Call<T>(method, args));

    public Task<JsonElement> CallAsync(string method, JsonObject? args = null)
        => Task.Run(() => Call(method, args));

    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }
        Native.catclaw_destroy(_handle);
        _handle = IntPtr.Zero;
    }
}
