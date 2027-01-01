using System.Net;
using System.Net.Sockets;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 优先走 IPv4 的 <see cref="SocketsHttpHandler"/>。
/// <para>实测部分源站（如 132130.xyz 的 Cloudflare 节点）IPv6 线路极慢或中途断流：
/// 同一个订阅地址走 IPv6 要 15~40 秒甚至只回一半内容，强制 IPv4 后能完整返回。
/// 系统默认解析到 IPv6 时 .NET HttpClient 会优先走 IPv6，表现为「手机上能用的源，电脑导入失败」。</para>
/// </summary>
internal static class Ipv4FirstHttp
{
    public static SocketsHttpHandler CreateHandler(bool decompression = true)
    {
        return new SocketsHttpHandler
        {
            AutomaticDecompression = decompression ? DecompressionMethods.All : DecompressionMethods.None,
            // 与手机 OkHttp 一致：优先 HTTP/2（实测同一源站 HTTP/1.1 更容易被卡在慢速传输上）
            EnableMultipleHttp2Connections = true,
            // 共享 HttpClient 的连接定期换新，避免 DNS 变更后长期复用旧 IP。
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                IPAddress[] addresses;
                try
                {
                    addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (System.Net.Sockets.SocketException)
                {
                    // 个别机器/时刻系统 DNS 会短暂返回 NO_DATA（11004），换同步解析再试一次。
                    addresses = Dns.GetHostAddresses(context.DnsEndPoint.Host);
                }
                if (addresses.Length == 0)
                {
                    throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound);
                }
                var ipv4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
                var targets = ipv4.Length > 0 ? ipv4 : addresses;
                Exception? lastError = null;
                foreach (var address in targets)
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true,
                    };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken)
                            .ConfigureAwait(false);
                        Diag(context.DnsEndPoint.Host, address, ipv4.Length > 0);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        socket.Dispose();
                    }
                }
                throw lastError ?? new SocketException((int)SocketError.HostNotFound);
            },
        };
    }

    private static void Diag(string host, IPAddress address, bool usedIpv4)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo", "tvbox");
            RollingLog.Append(
                Path.Combine(dir, "load-errors.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} HTTP-CONN host={host} addr={address} ipv={(usedIpv4 ? 4 : 6)}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
