using Microsoft.Extensions.Configuration;

namespace WebFileExplorer.Server.Configuration;

internal static class NetworkBindingConfiguration
{
    public const string NetworkBindingSection = "NetworkBinding";
    public const string AllowedPrefixKey = NetworkBindingSection + ":AllowedPrefix";
    public const string AllowedPrefixesKey = NetworkBindingSection + ":AllowedPrefixes";
    public const string PortKey = NetworkBindingSection + ":Port";

    public static string[] GetAllowedPrefixes(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var prefix = configuration[AllowedPrefixKey];
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            return [prefix.Trim()];
        }

        var prefixes = configuration.GetSection(AllowedPrefixesKey).Get<string[]>();
        if (prefixes is { Length: > 0 })
        {
            return prefixes
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToArray();
        }

        return [];
    }
}
