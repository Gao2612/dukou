namespace Dukou;

public static class SystemProxy
{
    /// <summary>
    /// Windows 的 ProxyServer 可能是「host:port」，也可能是「http=…;https=…;socks=…」，地址前可能带协议。
    /// 分协议写时，http 和 https 都得指向预期端口：只对上其中一个，另一半流量走的是别处。
    /// </summary>
    public static bool Matches(string server, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(server)) return false;
        var entries = server.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Contains('=') ? (Kind: x[..x.IndexOf('=')].ToLowerInvariant(), Address: x[(x.IndexOf('=') + 1)..]) : (Kind: "", Address: x)).ToArray();
        bool Ours(string address)
        {
            address = address.Trim().TrimEnd('/').ToLowerInvariant();
            int scheme = address.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) address = address[(scheme + 3)..];
            address = address.Replace("[::1]", "127.0.0.1").Replace("localhost", "127.0.0.1");
            return address == settings.ProxyAddress.ToLowerInvariant().Replace("localhost", "127.0.0.1") || address == "127.0.0.1:" + settings.ProxyPort;
        }
        var plain = entries.Where(x => x.Kind == "").ToArray();
        if (plain.Length > 0) return plain.All(x => Ours(x.Address));
        var web = entries.Where(x => x.Kind is "http" or "https").ToArray();
        return web.Any(x => x.Kind == "https") && web.All(x => Ours(x.Address)) || web.Length == 0 && entries.Any(x => x.Kind == "socks" && Ours(x.Address));
    }
}
