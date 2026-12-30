using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
namespace Dukou.Tests;

/// <summary>用真的 Mihomo 内核跑一遍生成的脚本。需要环境变量 DUKOU_MIHOMO 指向内核，并装有 node；没设就跳过。节点是本机假的，不联网。</summary>
public sealed class RealMihomoFact : FactAttribute
{
    public RealMihomoFact() { if (Environment.GetEnvironmentVariable("DUKOU_MIHOMO") is null or "") Skip = "没有设置 DUKOU_MIHOMO"; }
}

public class RealMihomoTests : TempFolder
{
    const int Port = 27897, Control = 29090;

    /// <summary>假节点：收到什么请求都用自己的名字回答；测速地址回 204。</summary>
    static int Node(string name, CancellationToken stop)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); stop.Register(listener.Stop);
        _ = Task.Run(async () => { while (!stop.IsCancellationRequested) try { _ = Answer(await listener.AcceptTcpClientAsync(stop)); } catch { } }, stop);
        return ((IPEndPoint)listener.LocalEndpoint).Port;

        async Task Answer(TcpClient client)
        {
            using (client)
                try
                {
                    var s = client.GetStream();
                    string host = (await Head(s)).Split(' ')[1];
                    await s.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
                    await Head(s);
                    await s.WriteAsync(Encoding.UTF8.GetBytes(host.Contains("gstatic") ? "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\n\r\n" : $"HTTP/1.1 200 OK\r\nContent-Length: {name.Length}\r\nConnection: close\r\n\r\n{name}"));
                }
                catch { }
        }
        static async Task<string> Head(NetworkStream s)
        {
            var b = new List<byte>(); var one = new byte[1];
            while (!Encoding.ASCII.GetString([.. b]).EndsWith("\r\n\r\n")) { if (await s.ReadAsync(one) == 0) throw new IOException(); b.Add(one[0]); }
            return Encoding.ASCII.GetString([.. b]);
        }
    }

    static async Task<string> Ask(string program, int port)
    {
        using var p = Process.Start(new ProcessStartInfo(program, ["-s", "--max-time", "5", "-x", "http://127.0.0.1:" + port, "http://example.test/"]) { RedirectStandardOutput = true, UseShellExecute = false });
        string text = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync(); return text;
    }

    [RealMihomoFact]
    public async Task ScriptAndGateWorkOnTheRealCore()
    {
        using var stop = new CancellationTokenSource();
        var settings = new Settings();
        string home = Path.Combine(Root, "home"), list = Path.Combine(home, EntryScript.ListFile), config = Path.Combine(home, "config.yaml");
        Directory.CreateDirectory(home);
        string curl = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "curl.exe") : "/usr/bin/curl";
        string app = Path.Combine(Root, "app.exe"), other = Path.Combine(Root, "other.exe");
        File.Copy(curl, app); File.Copy(curl, other);
        int sg = Node("SG", stop.Token), jp = Node("JP", stop.Token);

        void Configure(bool withNode)
        {
            string node(string name, int port) => $"{{name:'{name}',type:'http',server:'127.0.0.1',port:{port}}}";
            string js = EntryScript.Build(settings).Replace("https://www.gstatic", "http://www.gstatic") + $$"""
                const pipe = String.raw`{{(OperatingSystem.IsWindows() ? @"\\.\pipe\mihomo-dukou-test" : "")}}`;
                let c = {'mixed-port':{{Port}},'external-controller':'127.0.0.1:{{Control}}',mode:'rule',dns:{enable:false},proxies:[{{(withNode ? node("🇸🇬 新加坡 01", sg) + "," : "")}}{{node("日本 01", jp)}}],
                  'proxy-groups':[{name:'默认',type:'select',proxies:['日本 01']}],rules:['MATCH,默认']};
                if (pipe) c['external-controller-pipe'] = pipe;
                c = main(main(c)); // 套两遍结果也一样
                require('fs').writeFileSync(String.raw`{{config}}`, JSON.stringify(c));
                """;
            string script = Path.Combine(Root, "run.js"); File.WriteAllText(script, js);
            using var p = Process.Start("node", [script]); p.WaitForExit(); Assert.Equal(0, p.ExitCode);
        }

        Configure(true);
        using var core = Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("DUKOU_MIHOMO"), ["-d", home]) { RedirectStandardOutput = true, UseShellExecute = false });
        _ = core.StandardOutput.ReadToEndAsync(stop.Token);
        try
        {
            using var clash = OperatingSystem.IsWindows() ? Mihomo.OverPipe("mihomo-dukou-test") : new Mihomo(async c => { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(IPAddress.Loopback, Control, c); return new NetworkStream(s, true); });
            for (int i = 0; ; i++) try { await clash.Version(); break; } catch when (i < 40) { await Task.Delay(250); }
            string region = "SG";
            var item = new AppRule { File = app, Mode = 1, UseEntry = true };
            var entry = new Entry(Files, (_, _) => Task.FromResult(new RegionResult(region)), () => list, _ => { });
            Task<EntryStatus> Tick() => entry.Tick(clash, settings, [item], x => [x.File]);

            Assert.Equal("", await Ask(app, settings.EntryPort)); // 默认断开
            var status = await Tick();
            Assert.True(status.Open, status.ToString()); Assert.Equal(1, status.Nodes);
            Assert.Equal("SG", await Ask(app, settings.EntryPort));
            Assert.Equal("SG", await Ask(app, Port)); // 连平常的端口，也按程序认出来
            Assert.Equal("JP", await Ask(other, Port)); // 别的应用不受影响
            region = "JP"; Assert.Equal(EntryState.Blocked, (await Tick()).State);
            Assert.Equal("", await Ask(app, Port)); Assert.Equal("JP", await Ask(other, Port));

            Configure(false); // 换成没有新加坡节点的订阅
            using var http = new HttpClient();
            (await http.PutAsync($"http://127.0.0.1:{Control}/configs?force=true", new StringContent("{\"path\":\"\",\"payload\":\"\"}"))).EnsureSuccessStatusCode();
            region = "SG"; Assert.Equal(EntryState.NoNodes, (await Tick()).State);
            Assert.Equal("", await Ask(app, Port)); Assert.Equal("", await Ask(app, settings.EntryPort)); Assert.Equal("JP", await Ask(other, Port));
        }
        finally { core.Kill(); await core.WaitForExitAsync(); stop.Cancel(); }
    }
}
