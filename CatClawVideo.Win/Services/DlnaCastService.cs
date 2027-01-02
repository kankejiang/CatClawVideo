using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace CatClawVideo.Win.Services;

/// <summary>发现到的 DLNA 渲染设备。</summary>
public sealed class DlnaDevice
{
    public string Name { get; init; } = "";
    public string Location { get; init; } = "";
    public string ControlUrl { get; init; } = "";
    public string ServiceType { get; init; } = "urn:schemas-upnp-org:service:AVTransport:1";

    public override string ToString() => Name;
}

/// <summary>
/// 最简 DLNA / UPnP AVTransport 投屏：SSDP 发现 MediaRenderer → 读取设备描述 XML →
/// 调用 SetAVTransportURI + Play。不依赖第三方库，失败给出可读原因。
/// </summary>
public static class DlnaCastService
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
    };

    public static async Task<List<DlnaDevice>> DiscoverAsync(
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(2.5);
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var udp = new UdpClient(AddressFamily.InterNetwork))
        {
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            udp.EnableBroadcast = true;
            var search = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 2\r\n" +
                "ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n" +
                "USER-AGENT: Windows/10 UPnP/1.0 CatClawVideo/1.0\r\n\r\n");
            try
            {
                await udp.SendAsync(search, search.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900))
                    .ConfigureAwait(false);
            }
            catch
            {
                // 部分网络禁用组播：仍尝试保留已有列表返回空
                return new List<DlnaDevice>();
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(wait);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var recv = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(recv.Buffer);
                    foreach (var line in text.Split('\n'))
                    {
                        if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                        {
                            var loc = line[9..].Trim();
                            if (Uri.TryCreate(loc, UriKind.Absolute, out var uri))
                            {
                                locations.Add(uri.ToString());
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }

        var tasks = locations.Select(loc => ResolveDeviceAsync(loc, cancellationToken)).ToList();
        var devices = new List<DlnaDevice>();
        foreach (var task in tasks)
        {
            try
            {
                var device = await task.ConfigureAwait(false);
                if (device is not null &&
                    devices.All(d => !string.Equals(d.ControlUrl, device.ControlUrl, StringComparison.OrdinalIgnoreCase)))
                {
                    devices.Add(device);
                }
            }
            catch
            {
            }
        }
        return devices;
    }

    private static async Task<DlnaDevice?> ResolveDeviceAsync(string location, CancellationToken ct)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var locUri))
        {
            return null;
        }
        var xmlText = await Http.GetStringAsync(locUri, ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xmlText);
        var deviceNode = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
        if (deviceNode is null)
        {
            return null;
        }
        var name = deviceNode.Elements().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = deviceNode.Elements().FirstOrDefault(e => e.Name.LocalName == "modelName")?.Value?.Trim();
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            name = locUri.Host;
        }
        var service = doc.Descendants()
            .Where(e => e.Name.LocalName == "service")
            .FirstOrDefault(e =>
            {
                var type = e.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value ?? "";
                return type.Contains("AVTransport", StringComparison.OrdinalIgnoreCase);
            });
        if (service is null)
        {
            return null;
        }
        var serviceType = service.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value?.Trim()
                          ?? "urn:schemas-upnp-org:service:AVTransport:1";
        var control = service.Elements().FirstOrDefault(x => x.Name.LocalName == "controlURL")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(control))
        {
            return null;
        }
        Uri controlUri;
        if (Uri.TryCreate(control, UriKind.Absolute, out var abs))
        {
            controlUri = abs;
        }
        else
        {
            controlUri = new Uri(locUri, control);
        }
        return new DlnaDevice
        {
            Name = name,
            Location = location,
            ControlUrl = controlUri.ToString(),
            ServiceType = serviceType,
        };
    }

    public static async Task CastAsync(DlnaDevice device, string mediaUrl, string title,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(device.ControlUrl))
        {
            throw new InvalidOperationException("设备缺少 AVTransport 控制地址");
        }
        if (!Uri.TryCreate(mediaUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("当前播放地址不是可投屏的 http(s) 直链");
        }
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("当前是本地代理/本地文件地址，电视端无法访问；请改用浏览器可直连的线路");
        }
        var didl = BuildDidl(title, mediaUrl);
        await SoapAsync(device, "SetAVTransportURI",
            $"<InstanceID>0</InstanceID><CurrentURI>{XmlEscape(mediaUrl)}</CurrentURI>" +
            $"<CurrentURIMetaData>{XmlEscape(didl)}</CurrentURIMetaData>", cancellationToken).ConfigureAwait(false);
        await SoapAsync(device, "Play",
            "<InstanceID>0</InstanceID><Speed>1</Speed>", cancellationToken).ConfigureAwait(false);
    }

    private static string BuildDidl(string title, string url)
    {
        var safeTitle = XmlEscape(string.IsNullOrWhiteSpace(title) ? "CatClawVideo" : title);
        return "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" " +
               "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" " +
               "xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">" +
               "<item id=\"catclaw-1\" parentID=\"0\" restricted=\"1\">" +
               $"<dc:title>{safeTitle}</dc:title>" +
               "<upnp:class>object.item.videoItem</upnp:class>" +
               $"<res protocolInfo=\"http-get:*:video/*:*\">{XmlEscape(url)}</res>" +
               "</item></DIDL-Lite>";
    }

    private static async Task SoapAsync(DlnaDevice device, string action, string body, CancellationToken ct)
    {
        var soap = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                   "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                   "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                   $"<u:{action} xmlns:u=\"{device.ServiceType}\">{body}</u:{action}>" +
                   "</s:Body></s:Envelope>";
        using var request = new HttpRequestMessage(HttpMethod.Post, device.ControlUrl)
        {
            Content = new StringContent(soap, Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{device.ServiceType}#{action}\"");
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var brief = text.Length > 160 ? text[..160] : text;
            throw new InvalidOperationException($"电视返回 HTTP {(int)response.StatusCode}：{brief}");
        }
    }

    private static string XmlEscape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
