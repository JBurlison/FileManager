# Deployment Guide

## Network Configuration

Web File Explorer enforces strict network binding and IP allow-listing so that it is only reachable from explicitly configured private subnets or addresses.

### Configuring Allowed Networks

Configure `NetworkBinding:AllowedPrefixes` (or the legacy single `NetworkBinding:AllowedPrefix` key) in `appsettings.json`, environment variables, or another ASP.NET Core configuration provider. Supported formats:

- **CIDR notation** (recommended): `"10.0.0.0/24"`, `"192.168.1.0/24"`, `"fe80::/10"`
- **Exact IP literal**: `"10.0.0.15"`, `"127.0.0.1"`
- **Delimiter-terminated legacy prefix**: `"10.0.0."`, `"192.168.1."`

```json
{
  "NetworkBinding": {
    "AllowedPrefixes": ["10.0.0.0/24", "192.168.1.0/24"],
    "Port": 5000
  },
  "Explorer": {
    "AuthorizedRoots": [
      "C:\\Shared"
    ],
    "AllowEmptyRecycleBin": false,
    "MaxExtractSizeBytes": 2147483648,
    "MaxExtractEntries": 10000
  }
}
```

Or via environment variables:

```
NetworkBinding__AllowedPrefixes__0=10.0.0.0/24
NetworkBinding__Port=5000
Explorer__AuthorizedRoots__0=C:\Shared
Explorer__AllowEmptyRecycleBin=false
```

### Finding the Effective Listening Address

At startup, the server scans active (`Up`) network interfaces matching the allow-list (preferring non-loopback interfaces) and logs the bound URLs:

```
info: WebFileExplorer.Server[0]
      Binding to allowed local address(es): http://10.0.0.15:5000
```

In `Production`, if no active interface matches the configured allow-list, startup terminates with an `InvalidOperationException`. In `Development`, it falls back to `http://127.0.0.1:{Port}` and permits loopback requests.

### Application Layer Enforcement

- **IP Allow-List (`AllowedIPMiddleware`):** Enforces source IP matching on `Connection.RemoteIpAddress` before serving static Blazor WebAssembly assets or API responses. Non-matching clients receive HTTP `403 Forbidden`.
- **Cross-Site Protection (`SameOriginCsrfMiddleware`):** Rejects state-mutating browser requests (`POST`, `PUT`, `DELETE`, `PATCH`) whose `Sec-Fetch-Site` is `cross-site` or whose `Origin` header does not match the server host and port.
- **Authorized Roots & Recycle Bin Scoping:** All filesystem operations—including soft-deletes, Recycle Bin listing, restore, and per-item permanent delete—are restricted to `Explorer:AuthorizedRoots` (with full-path symlink/junction resolution). Emptying the global Recycle Bin is disabled by default unless `Explorer:AllowEmptyRecycleBin` is explicitly set to `true`.
