using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
namespace Dukou;

/// <summary>通过命名管道访问 Clash Verge / Mihomo 的控制接口。</summary>
public sealed class Mihomo : IClash, IDisposable
{
    public const string Unavailable = "控制接口不可用";
    readonly HttpClient http;

    public Mihomo(Func<CancellationToken, ValueTask<Stream>> connect)
    {
        http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectCallback = (_, cancel) => connect(cancel) }) { BaseAddress = new Uri("http://mihomo/"), Timeout = TimeSpan.FromSeconds(4) };
    }

    public static Mihomo OverPipe(string name) => new(async cancel =>
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(1500, cancel); return pipe; } catch { await pipe.DisposeAsync(); throw; }
    });

    static string[] PipeNames()
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName)
                .Where(n => n.StartsWith("verge-mihomo", StringComparison.Ordinal) || n.StartsWith("mihomo", StringComparison.Ordinal)).ToArray();
        }
        catch { return []; }
    }

    /// <summary>挨个试现有管道，返回第一个答得上版本号的；都不行返回 null。用完要释放。</summary>
    public static async Task<(Mihomo Client, string Version)?> Find()
    {
        foreach (var name in PipeNames())
        {
            var client = OverPipe(name);
            try { return (client, await client.Version()); } catch { client.Dispose(); }
        }
        return null;
    }

    public async Task<string> Version() => "Mihomo " + (await http.GetFromJsonAsync<JsonElement>("version")).GetProperty("version").GetString();

    public async Task<ClashView> Look()
    {
        var mode = (await http.GetFromJsonAsync<JsonElement>("configs")).GetProperty("mode").GetString();
        var groups = new Dictionary<string, ProxyGroup>();
        foreach (var p in (await http.GetFromJsonAsync<JsonElement>("proxies")).GetProperty("proxies").EnumerateObject())
            if (p.Value.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Array)
                groups[p.Name] = new(p.Value.TryGetProperty("now", out var now) ? now.GetString() : "", all.EnumerateArray().Select(x => x.GetString()).ToArray());
        int? listed = (await http.GetFromJsonAsync<JsonElement>("providers/rules")).GetProperty("providers").TryGetProperty(EntryScript.AppList, out var list) ? list.GetProperty("ruleCount").GetInt32() : null;
        var connections = new List<Connection>();
        if ((await http.GetFromJsonAsync<JsonElement>("connections")).GetProperty("connections") is { ValueKind: JsonValueKind.Array } open)
            foreach (var c in open.EnumerateArray())
            {
                var about = c.GetProperty("metadata");
                string Text(string name) => about.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
                connections.Add(new(c.GetProperty("id").GetString(), Text("processPath"), Text("inboundName"), c.GetProperty("chains").EnumerateArray().Select(x => x.GetString()).ToArray()));
            }
        return new(mode, groups, listed, [.. connections]);
    }

    public async Task Choose(string group, string option) => (await http.PutAsJsonAsync("proxies/" + Uri.EscapeDataString(group), new { name = option })).EnsureSuccessStatusCode();
    public async Task ReloadList() => (await http.PutAsync("providers/rules/" + Uri.EscapeDataString(EntryScript.AppList), null)).EnsureSuccessStatusCode();
    public async Task Disconnect(string id) => await http.DeleteAsync("connections/" + Uri.EscapeDataString(id));

    public void Dispose() => http.Dispose();
}

public record RegionResult(string Region, string Address = "");

/// <summary>经本机代理向两个独立来源查出口地区。</summary>
public sealed class RegionProbe(TimeProvider clock = null)
{
    // ipinfo 免登录每个出口 IP 每天约 1000 次，30 秒一查会用完；出口 IP 没变时沿用 5 分钟内的结果。
    static readonly TimeSpan Reuse = TimeSpan.FromMinutes(5);
    readonly TimeProvider clock = clock ?? TimeProvider.System;
    volatile Hit last;
    record Hit(string Address, string Code, long At);

    public Task<RegionResult> Check(string proxyUrl, bool fresh) =>
        Check(new HttpClientHandler { Proxy = new WebProxy(proxyUrl), UseProxy = true, AllowAutoRedirect = false }, fresh);

    public async Task<RegionResult> Check(HttpMessageHandler handler, bool fresh)
    {
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        async Task<string> Get(string url) { try { return (await http.GetStringAsync(url)).Trim(); } catch { return ""; } }
        var trace = (await Get("https://www.cloudflare.com/cdn-cgi/trace")).Split('\n');
        string Field(string name) => trace.FirstOrDefault(x => x.StartsWith(name, StringComparison.Ordinal))?[name.Length..].Trim() ?? "";
        string address = Field("ip="), cloudflare = Code(Field("loc="));
        var hit = last;
        if (!fresh && hit != null && address != "" && hit.Address == address && clock.GetElapsedTime(hit.At) < Reuse) return new(Regions.Join(hit.Code, cloudflare), address);
        string ipinfo = Code(await Get("https://ipinfo.io/country"));
        last = address != "" && ipinfo != "" ? new Hit(address, ipinfo, clock.GetTimestamp()) : null;
        return new(Regions.Join(ipinfo, cloudflare), address);
    }

    static string Code(string s) => Regions.IsCode(s) ? s : "";
}
