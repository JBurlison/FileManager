using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace WebFileExplorer.Server.Configuration;

public static class NetworkBindingExtensions
{
    public static string[] ConfigureNetworkBindings(
        this ConfigureWebHostBuilder builder,
        IConfiguration configuration,
        bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        var allowedPrefixes = NetworkBindingConfiguration.GetAllowedPrefixes(configuration);
        var allowList = new IpAllowList(allowedPrefixes);
        var port = configuration.GetValue<int?>(NetworkBindingConfiguration.PortKey) ?? 5000;

        var bindingAddresses = FindBindingAddresses(allowList);
        if (bindingAddresses.Count > 0)
        {
            var urls = bindingAddresses
                .Select(addr => FormatHttpUrl(addr, port))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            builder.UseUrls(urls);
            return urls;
        }

        if (isDevelopment)
        {
            var fallbackUrl = $"http://127.0.0.1:{port}";
            builder.UseUrls(fallbackUrl);
            return [fallbackUrl];
        }

        var configuredPrefixes = allowedPrefixes.Length == 0 ? "<none>" : string.Join(", ", allowedPrefixes);
        throw new InvalidOperationException($"FATAL ERROR: No network interfaces matching '{configuredPrefixes}' found. The application strictly requires a configured local network. Shutting down.");
    }

    internal static string FormatHttpUrl(IPAddress address, int port)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Strip any IPv6 link-local scope id before formatting bracketed URL literal.
            var cleanBytes = address.GetAddressBytes();
            var cleanIp = new IPAddress(cleanBytes);
            return $"http://[{cleanIp}]:{port}";
        }

        return $"http://{address}:{port}";
    }

    private static List<IPAddress> FindBindingAddresses(IpAllowList allowList)
    {
        var nonLoopback = new List<IPAddress>();
        var loopback = new List<IPAddress>();

        if (allowList.IsEmpty)
        {
            return nonLoopback;
        }

        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var unicastAddress in networkInterface.GetIPProperties().UnicastAddresses)
            {
                var address = unicastAddress.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork &&
                    address.AddressFamily != AddressFamily.InterNetworkV6)
                {
                    continue;
                }

                if (!allowList.Matches(address))
                {
                    continue;
                }

                if (IPAddress.IsLoopback(address))
                {
                    loopback.Add(address);
                }
                else
                {
                    nonLoopback.Add(address);
                }
            }
        }

        // Prefer non-loopback LAN interfaces first while still binding all matching addresses.
        nonLoopback.AddRange(loopback);
        return nonLoopback;
    }
}
