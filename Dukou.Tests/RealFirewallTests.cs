using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
namespace Dukou.Tests;

/// <summary>
/// 在真的 Windows 防火墙上跑，会写入并删除规则。只有设了环境变量 DUKOU_REAL_FIREWALL=1（自动构建里才设）并且是管理员时才执行，
/// 平时在自己电脑上 dotnet test 不会动防火墙。
/// </summary>
public sealed class RealFirewallFact : FactAttribute
{
    public RealFirewallFact()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("DUKOU_REAL_FIREWALL") != "1") Skip = "只在自动构建的 Windows 上跑";
    }
}

[Collection("firewall")]
public class RealFirewallTests : TempFolder
{
    static readonly string Program = Environment.GetEnvironmentVariable("DUKOU_EXE");

    string Curl()
    {
        // curl.exe 在 Windows 目录里，复制出来才属于可以限制的程序。
        string copy = Path.Combine(Root, "probe.exe");
        if (!File.Exists(copy)) File.Copy(Path.Combine(Environment.SystemDirectory, "curl.exe"), copy);
        return copy;
    }

    static int Run(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true });
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }

    static bool Reaches(string curl, string url) => Run(curl, "-sS", "--noproxy", "*", "--connect-timeout", "6", "--max-time", "10", "-o", "NUL", url) == 0;

    static string Serve(CancellationToken stop)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        stop.Register(listener.Stop);
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(stop);
                    var buffer = new byte[4096];
                    await client.GetStream().ReadAsync(buffer, stop);
                    await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), stop);
                }
                catch { }
            }
        }, stop);
        return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
    }

    [RealFirewallFact]
    public void LimitsTheInternetButNeverThisComputer()
    {
        using var stop = new CancellationTokenSource();
        string curl = Curl(), local = Serve(stop.Token);
        const string outside = "https://www.cloudflare.com/cdn-cgi/trace";
        try
        {
            Assert.True(Reaches(curl, outside), "没有规则时应该能连外网");
            foreach (int mode in new[] { 1, 2 })
            {
                Assert.Equal(Codes.Done, new Plan { Set = [new() { File = curl, Mode = mode }] }.Run(Firewall.Policy(), Firewall.NewRule));
                var rule = Assert.Single(Firewall.Read().Rules, x => x.Name == AppPaths.Key(curl));
                Assert.True(Firewall.Matches(rule, mode), "读回来的规则：" + rule);
                Assert.False(Reaches(curl, outside), "模式 " + mode + " 应该连不上外网");
                // Windows 防火墙不拦本机回环，「阻止出站」也一样。所以光靠防火墙没法让应用只用某一个本机端口。
                Assert.True(Reaches(curl, local), "模式 " + mode + " 应该仍能连本机");
            }
            Assert.Equal(Codes.Done, Firewall.Remove(Firewall.Policy(), AppPaths.Key(curl)));
            Assert.True(Reaches(curl, outside), "删掉规则后应该恢复");
        }
        finally { Firewall.Remove(Firewall.Policy(), AppPaths.Key(curl)); stop.Cancel(); }
    }

    [RealFirewallFact]
    public void RepairsRealRules()
    {
        string file = Curl(), key = AppPaths.Key(file);
        try
        {
            Assert.Equal(Codes.Done, Firewall.Write(Firewall.Policy(), Firewall.NewRule, file, 1));
            foreach (var change in new Action<dynamic>[] { r => r.Enabled = false, r => r.Action = 1, r => r.Profiles = 1, r => r.RemoteAddresses = "1.2.3.4", r => r.Protocol = 6, r => r.Direction = 1 })
            {
                change(((dynamic)Firewall.Policy()).Rules.Item(key));
                Assert.False(Firewall.Matches(Firewall.Read().Rules.Single(x => x.Name == key), 1));
                Assert.Equal(Codes.Done, Firewall.Write(Firewall.Policy(), Firewall.NewRule, file, 1));
                Assert.True(Firewall.Matches(Assert.Single(Firewall.Read().Rules, x => x.Name == key), 1));
            }
        }
        finally { Firewall.Remove(Firewall.Policy(), key); }
        Assert.DoesNotContain(Firewall.Read().Rules, x => x.Name == key);
    }

    [RealFirewallFact]
    public void ProgramCarriesOutPlansFromTheCommandLine()
    {
        string file = Curl(), key = AppPaths.Key(file);
        bool Has() => Firewall.Read().Rules.Any(x => x.Name == key);
        try
        {
            var args = new Plan { Set = [new() { File = file, Mode = 1 }] }.Write(Root);
            Assert.Equal(Codes.Done, Run(Program, args)); Assert.True(Has());
            File.AppendAllText(args[1], " ");
            Assert.Equal(Codes.PlanChanged, Run(Program, args));
            Assert.Equal(Codes.Done, Run(Program, "--rule", file, "0")); Assert.False(Has());
            Assert.Equal(Codes.Done, Run(Program, "--rule", file, "2")); Assert.True(Has());
            Assert.Equal(Codes.Done, Run(Program, "--pauseall")); Assert.False(Has());
            Assert.Equal(Codes.BadArguments, Run(Program, "--rule", file, "x"));
            Assert.Equal(Codes.Refused, Run(Program, "--rule", Path.Combine(Environment.SystemDirectory, "curl.exe"), "1"));
            // 没有列表时必须报错，不能当成恢复成功。
            Assert.False(File.Exists(DataFiles.Default.Rules));
            Assert.Equal(Codes.NoList, Run(Program, "--restoreall"));
            RuleStore.Save(DataFiles.Default, [new AppRule { File = file, Mode = 1 }, new AppRule { File = Path.Combine(Root, "gone.exe"), Mode = 1 }]);
            Assert.Equal(Codes.Done, Run(Program, "--restoreall")); Assert.True(Has());
        }
        finally { Firewall.Remove(Firewall.Policy(), key); File.Delete(DataFiles.Default.Rules); }
    }
}
