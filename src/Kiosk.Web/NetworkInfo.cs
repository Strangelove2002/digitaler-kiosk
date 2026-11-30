using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Kiosk.Web;

public static class NetworkInfo
{
    /// <summary>Adressen, unter denen andere Geräte im Netzwerk den Kiosk erreichen.</summary>
    public static IEnumerable<string> GetLanUrls(int port)
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = ua.Address.ToString();
                if (ip.StartsWith("169.254.")) continue;   // keine echte Netzwerkadresse
                yield return $"http://{ip}:{port}";
            }
        }
    }
}
