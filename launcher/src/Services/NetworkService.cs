using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using QRCoder;

namespace LlamaLauncher.Services;

public sealed record NetworkAdapterOption(string IpAddress, string AdapterName, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed class NetworkService
{
    private static readonly string[] ExcludedKeywords =
    [
        "vEthernet",
        "WSL",
        "Hyper-V",
        "VirtualBox",
        "VMware",
        "Loopback",
        "Docker",
        "Tailscale",
        "ZeroTier",
        "Radmin",
        "Meta",
        "Clash",
        "Mihomo",
        "sing-box",
        "Wintun",
        "TAP-Windows"
    ];

    public List<NetworkAdapterOption> GetLanIpv4Addresses()
    {
        var candidates = new List<(int Priority, NetworkAdapterOption Option)>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var nameAndDesc = $"{ni.Name} {ni.Description}";
                if (ExcludedKeywords.Any(k => nameAndDesc.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var ipProps = ni.GetIPProperties();
                bool hasGateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any));

                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    if (IPAddress.IsLoopback(unicast.Address))
                        continue;

                    var ipStr = unicast.Address.ToString();
                    // 排除 APIPA 169.254.x.x
                    if (ipStr.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;

                    // 有默认网关的真实局域网网卡始终优先于无网关的虚拟/热点网卡
                    int priority = hasGateway ? 0 : 40;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        priority += 0;
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                        priority += 5;
                    else
                        priority += 15;

                    // 优先私网网段（192.168 / 10 / 172.16-31）
                    if (!IsPrivateLanAddress(unicast.Address))
                        priority += 20;

                    // Windows 移动热点默认共享段 192.168.137.1 保留在备选列表中并清晰标注
                    bool isHotspot = ipStr == "192.168.137.1" ||
                                     nameAndDesc.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase);
                    if (isHotspot)
                        priority += 30;

                    var label = isHotspot
                        ? $"{ipStr} (移动热点 / {ni.Name})"
                        : $"{ipStr} ({ni.Name})";

                    var option = new NetworkAdapterOption(
                        ipStr,
                        ni.Name,
                        label);

                    candidates.Add((priority, option));
                }
            }
        }
        catch
        {
        }

        var result = candidates
            .OrderBy(c => c.Priority)
            .ThenBy(c => c.Option.IpAddress, StringComparer.Ordinal)
            .Select(c => c.Option)
            .DistinctBy(o => o.IpAddress)
            .ToList();

        if (result.Count == 0)
        {
            result.Add(new NetworkAdapterOption("127.0.0.1", "本机回环", "127.0.0.1 (仅本机)"));
        }

        return result;
    }

    public BitmapImage? GenerateQrCode(string content, int pixelsPerModule = 8)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            using var qrGenerator = new QRCodeGenerator();
            using var qrCodeData = qrGenerator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
            using var qrCode = new PngByteQRCode(qrCodeData);
            // 外层白色卡片已提供足够静默区，关闭库自带的宽白边让二维码本体更饱满
            byte[] pngBytes = qrCode.GetGraphic(pixelsPerModule, drawQuietZones: false);

            var bitmap = new BitmapImage();
            using (var ms = new MemoryStream(pngBytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
            }
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPrivateLanAddress(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4)
            return false;

        return bytes[0] == 10 ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31);
    }
}
