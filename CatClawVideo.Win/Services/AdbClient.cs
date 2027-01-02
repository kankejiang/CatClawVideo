using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 极简 ADB 客户端（直连 127.0.0.1 的明文 adbd；Tinydroid 的 adb 端口见 TinydroidRuntimeService.AdbPort = 23333）。
/// <para>Tinydroid 的 adb 只监听本机且不要求 RSA 签名，所以不需要随包带 adb.exe：
/// 这里直接实现 adb 传输协议（CNXN/OPEN/OKAY/WRTE/CLSE），用于：</para>
/// <list type="bullet">
/// <item><description>shell / exec 执行 am、pm 命令（启动桥 APK、安装 APK）；</description></item>
/// <item><description>把宿主端口转发到设备上的 tcp 端口（桥 19600、壳代理 9978、GoProxy 5266）。</description></item>
/// </list>
/// </summary>
internal sealed class AdbClient : IDisposable
{
    private const uint Version = 0x01000001;
    private const int MaxPayloadLimit = 256 * 1024;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _net;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, AdbStream> _streams = new();
    private readonly TaskCompletionSource<bool> _handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextId = 1;
    private int _maxPayload = MaxPayloadLimit;
    private volatile bool _disposed;

    private AdbClient(TcpClient tcp)
    {
        _tcp = tcp;
        _net = tcp.GetStream();
    }

    public int MaxPayload => _maxPayload;

    /// <summary>连接设备并完成 CNXN 握手。失败/超时抛异常。</summary>
    public static async Task<AdbClient> ConnectAsync(string host, int port, TimeSpan timeout,
        CancellationToken ct = default)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            var adb = new AdbClient(tcp);
            _ = Task.Run(adb.ReadLoopAsync);
            var banner = Encoding.UTF8.GetBytes("host::features=shell_v2,cmd\0");
            await adb.SendAsync("CNXN", Version, MaxPayloadLimit, banner, cts.Token).ConfigureAwait(false);
            await adb._handshake.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            return adb;
        }
        catch
        {
            try { tcp.Dispose(); } catch { }
            throw;
        }
    }

    public async Task<string> ShellAsync(string command, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var stream = await OpenAsync("shell:" + command, cts.Token).ConfigureAwait(false);
        return await ReadAllAsync(stream, cts.Token).ConfigureAwait(false);
    }

    /// <summary>通过 exec:cmd package install -r -S 流式安装 APK；失败回退 sync 推送 + pm install。</summary>
    public async Task InstallApkAsync(byte[] apk, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        string firstError;
        try
        {
            using var stream = await OpenAsync($"exec:cmd package install -r -S {apk.Length}", cts.Token)
                .ConfigureAwait(false);
            await stream.WriteAsync(apk, cts.Token).ConfigureAwait(false);
            var output = await ReadAllAsync(stream, cts.Token).ConfigureAwait(false);
            if (output.Contains("Success", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            firstError = output.Trim();
        }
        catch (Exception ex)
        {
            firstError = ex.Message;
        }

        // 回退：sync 推送到 /data/local/tmp 再 pm install
        var remote = "/data/local/tmp/catclaw-bridge.apk";
        await PushFileAsync(remote, apk, cts.Token).ConfigureAwait(false);
        var fallback = await ShellAsync("pm install -r " + remote, TimeSpan.FromSeconds(120), cts.Token)
            .ConfigureAwait(false);
        if (!fallback.Contains("Success", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"安装 bridge APK 失败：{(string.IsNullOrWhiteSpace(firstError) ? fallback.Trim() : firstError)} / {fallback.Trim()}");
        }
    }

    /// <summary>sync 协议推文件（SEND/DATA/DONE）。</summary>
    public async Task PushFileAsync(string remotePath, byte[] data, CancellationToken ct = default)
    {
        using var stream = await OpenAsync("sync:", ct).ConfigureAwait(false);
        await SendSyncAsync(stream, "SEND", Encoding.UTF8.GetBytes(remotePath), ct).ConfigureAwait(false);
        await ExpectOkayAsync(stream, ct).ConfigureAwait(false);
        const int chunk = 64 * 1024;
        for (var off = 0; off < data.Length; off += chunk)
        {
            var n = Math.Min(chunk, data.Length - off);
            var part = new byte[n];
            Buffer.BlockCopy(data, off, part, 0, n);
            await SendSyncAsync(stream, "DATA", part, ct).ConfigureAwait(false);
        }
        var mtime = BitConverter.GetBytes((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await SendSyncAsync(stream, "DONE", mtime, ct).ConfigureAwait(false);
        await ExpectOkayAsync(stream, ct).ConfigureAwait(false);
        try { await stream.CloseAsync().ConfigureAwait(false); } catch { }
    }

    private static async Task SendSyncAsync(AdbStream stream, string id, byte[] payload, CancellationToken ct)
    {
        var packet = new byte[8 + payload.Length];
        Encoding.ASCII.GetBytes(id, packet.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(packet, 8);
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
    }

    private static async Task ExpectOkayAsync(AdbStream stream, CancellationToken ct)
    {
        var header = new byte[8];
        await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        var id = Encoding.ASCII.GetString(header, 0, 4);
        var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        string? message = null;
        if (len > 0 && len < 1024 * 1024)
        {
            var body = new byte[len];
            await ReadExactAsync(stream, body, ct).ConfigureAwait(false);
            message = Encoding.UTF8.GetString(body).Trim();
        }
        if (id != "OKAY")
        {
            throw new IOException("adb sync 失败：" + (message ?? id));
        }
    }

    private static async Task ReadExactAsync(AdbStream stream, byte[] buffer, CancellationToken ct)
    {
        var off = 0;
        while (off < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(off, buffer.Length - off), ct).ConfigureAwait(false);
            if (n <= 0)
            {
                throw new EndOfStreamException("adb 流提前关闭");
            }
            off += n;
        }
    }

    /// <summary>打开设备 tcp 端口转发流（destination = "tcp:9978"）。</summary>
    public Task<AdbStream> OpenTcpAsync(int devicePort, CancellationToken ct = default)
        => OpenAsync("tcp:" + devicePort, ct);

    public async Task<AdbStream> OpenAsync(string destination, CancellationToken ct = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AdbClient));
        }
        var localId = (uint)Interlocked.Increment(ref _nextId);
        var stream = new AdbStream(this, localId);
        _streams[localId] = stream;
        try
        {
            await SendAsync("OPEN", localId, 0, Encoding.UTF8.GetBytes(destination + "\0"), ct).ConfigureAwait(false);
            await stream.OpenTcs.Task.WaitAsync(ct).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            _streams.TryRemove(localId, out _);
            stream.Abort();
            throw;
        }
    }

    internal async Task SendAsync(string command, uint arg0, uint arg1, ReadOnlyMemory<byte> payload,
        CancellationToken ct)
    {
        var packet = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(command, packet.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), arg1);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), (uint)payload.Length);
        uint sum = 0;
        foreach (var b in payload.Span)
        {
            sum += b;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), sum);
        var cmdValue = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), ~cmdValue);
        payload.Span.CopyTo(packet.AsSpan(24));
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _net.WriteAsync(packet, ct).ConfigureAwait(false);
            await _net.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    internal void Forget(uint localId) => _streams.TryRemove(localId, out _);

    private async Task ReadLoopAsync()
    {
        try
        {
            var header = new byte[24];
            while (!_disposed)
            {
                await ReadExactAsync(_net, header, 24).ConfigureAwait(false);
                var cmd = Encoding.ASCII.GetString(header, 0, 4);
                var arg0 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                var arg1 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
                if (len < 0 || len > 8 * 1024 * 1024)
                {
                    throw new IOException("adb 包长度非法: " + len);
                }
                var payload = len > 0 ? new byte[len] : null;
                if (payload is not null)
                {
                    await ReadExactAsync(_net, payload, payload.Length).ConfigureAwait(false);
                }
                switch (cmd)
                {
                    case "CNXN":
                        _maxPayload = Math.Clamp((int)arg1, 4096, MaxPayloadLimit);
                        _handshake.TrySetResult(true);
                        break;
                    case "AUTH":
                        _handshake.TrySetException(new InvalidOperationException("adbd 要求签名认证，无法连接"));
                        break;
                    case "OKAY":
                        // 设备→宿主包：arg0 = 设备流 id，arg1 = 宿主流 id（与 AOSP adb 一致）
                        if (_streams.TryGetValue(arg1, out var okStream))
                        {
                            if (okStream.RemoteId == 0)
                            {
                                okStream.RemoteId = arg0;
                                okStream.OpenTcs.TrySetResult(arg0);
                            }
                            okStream.OnWriteAck();
                        }
                        break;
                    case "WRTE":
                        if (_streams.TryGetValue(arg1, out var wStream))
                        {
                            await SendAsync("OKAY", arg1, arg0, ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                                .ConfigureAwait(false);
                            wStream.OnData(payload);
                        }
                        else
                        {
                            await SendAsync("CLSE", arg1, arg0, ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        break;
                    case "CLSE":
                        if (_streams.TryRemove(arg1, out var cStream))
                        {
                            cStream.OnRemoteClose();
                        }
                        break;
                    case "OPEN":
                        // 设备主动开的流（adb reverse）：本实现不支持，直接拒绝
                        await SendAsync("CLSE", 0, arg0, ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                            .ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            _handshake.TrySetException(ex);
            foreach (var s in _streams.Values)
            {
                s.OnRemoteClose(ex);
            }
            _streams.Clear();
        }
    }

    private static async Task ReadExactAsync(NetworkStream net, byte[] buffer, int count)
    {
        var off = 0;
        while (off < count)
        {
            var n = await net.ReadAsync(buffer.AsMemory(off, count - off)).ConfigureAwait(false);
            if (n <= 0)
            {
                throw new EndOfStreamException("adb 连接已断开");
            }
            off += n;
        }
    }

    private static async Task<string> ReadAllAsync(AdbStream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[8192];
        while (true)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0)
            {
                break;
            }
            sb.Append(Encoding.UTF8.GetString(buf, 0, n));
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try { _tcp.Dispose(); } catch { }
        foreach (var s in _streams.Values)
        {
            s.Abort();
        }
        _streams.Clear();
    }

    /// <summary>一条 adb 逻辑流（OPEN 后由设备 OKAY 接受）。</summary>
    internal sealed class AdbStream : IDisposable
    {
        private readonly AdbClient _owner;
        private readonly SemaphoreSlim _writeCredit = new(0, 1);
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(
            new UnboundedChannelOptions { SingleReader = true });
        public readonly uint LocalId;
        public uint RemoteId;
        public readonly TaskCompletionSource<uint> OpenTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[]? _pending;
        private int _pendingOffset;
        private volatile bool _remoteClosed;
        private int _closeSent;

        public AdbStream(AdbClient owner, uint localId)
        {
            _owner = owner;
            LocalId = localId;
        }

        public void OnData(byte[]? data)
        {
            if (data is { Length: > 0 })
            {
                _incoming.Writer.TryWrite(data);
            }
        }

        public void OnWriteAck()
        {
            if (_remoteClosed)
            {
                return;
            }
            try { _writeCredit.Release(); } catch (SemaphoreFullException) { }
        }

        public void OnRemoteClose(Exception? ex = null)
        {
            _remoteClosed = true;
            _incoming.Writer.TryComplete();
            if (!OpenTcs.Task.IsCompleted)
            {
                OpenTcs.TrySetException(ex ?? new IOException("adb 流被设备关闭"));
            }
            try { _writeCredit.Release(); } catch (SemaphoreFullException) { }
        }

        public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            var off = 0;
            while (off < data.Length)
            {
                if (_remoteClosed)
                {
                    throw new IOException("adb 流已关闭");
                }
                var n = Math.Min(_owner._maxPayload, data.Length - off);
                await _writeCredit.WaitAsync(ct).ConfigureAwait(false);
                if (_remoteClosed)
                {
                    throw new IOException("adb 流已关闭");
                }
                await _owner.SendAsync("WRTE", LocalId, RemoteId, data.Slice(off, n), ct).ConfigureAwait(false);
                off += n;
            }
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pending is not null && _pendingOffset < _pending.Length)
            {
                return CopyOut(buffer);
            }
            while (await _incoming.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (_incoming.Reader.TryRead(out var chunk))
                {
                    _pending = chunk;
                    _pendingOffset = 0;
                    return CopyOut(buffer);
                }
            }
            return 0;
        }

        private int CopyOut(Memory<byte> buffer)
        {
            var n = Math.Min(buffer.Length, _pending!.Length - _pendingOffset);
            _pending.AsSpan(_pendingOffset, n).CopyTo(buffer.Span);
            _pendingOffset += n;
            if (_pendingOffset >= _pending.Length)
            {
                _pending = null;
                _pendingOffset = 0;
            }
            return n;
        }

        public Task CloseAsync()
        {
            if (Interlocked.Exchange(ref _closeSent, 1) != 0)
            {
                return Task.CompletedTask;
            }
            _owner.Forget(LocalId);
            return _owner.SendAsync("CLSE", LocalId, RemoteId, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        }

        public void Abort()
        {
            _remoteClosed = true;
            _incoming.Writer.TryComplete();
            if (!OpenTcs.Task.IsCompleted)
            {
                OpenTcs.TrySetException(new IOException("adb 流已中止"));
            }
            try { _writeCredit.Release(); } catch (SemaphoreFullException) { }
        }

        public void Dispose()
        {
            try { _ = CloseAsync(); } catch { }
        }
    }
}

/// <summary>
/// 宿主端口 → 设备 tcp 端口的转发器：每个宿主连接对应一条 adb "tcp:&lt;port&gt;" 流。
/// 桥端口（19600）与壳代理端口（9978 / 5266）都靠它暴露到 127.0.0.1。
/// </summary>
internal sealed class AdbForwarder : IDisposable
{
    private readonly AdbClient _adb;
    private readonly int _devicePort;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();

    public int LocalPort { get; }

    public AdbForwarder(AdbClient adb, int devicePort, int localPort = 0)
    {
        _adb = adb;
        _devicePort = devicePort;
        // localPort=0 → 系统分配随机端口；>0 → 固定绑该端口（如 9978，接住壳 m3u8 正文里的 127.0.0.1:9978）
        _listener = new TcpListener(IPAddress.Loopback, localPort);
        _listener.Start();
        LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => PumpAsync(client));
        }
    }

    private async Task PumpAsync(TcpClient client)
    {
        AdbClient.AdbStream? stream = null;
        try
        {
            client.NoDelay = true;
            stream = await _adb.OpenTcpAsync(_devicePort, _cts.Token).ConfigureAwait(false);
            using var socket = client;
            var net = socket.GetStream();
            var up = Task.Run(async () =>
            {
                try
                {
                    var buf = new byte[65536];
                    int n;
                    while ((n = await net.ReadAsync(buf, _cts.Token).ConfigureAwait(false)) > 0)
                    {
                        await stream.WriteAsync(buf.AsMemory(0, n), _cts.Token).ConfigureAwait(false);
                    }
                }
                catch
                {
                }
                finally
                {
                    try { await stream.CloseAsync().ConfigureAwait(false); } catch { }
                }
            });
            var down = new byte[65536];
            int m;
            while ((m = await stream.ReadAsync(down, _cts.Token).ConfigureAwait(false)) > 0)
            {
                await net.WriteAsync(down.AsMemory(0, m), _cts.Token).ConfigureAwait(false);
            }
            try { await up.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        catch
        {
            try { client.Close(); } catch { }
            try { stream?.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _cts.Dispose();
    }
}
