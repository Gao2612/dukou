using System.Runtime.Versioning;
namespace Dukou;

public record FirewallRule(string Name, string Application, string Remote, bool Enabled, int Action, int Direction = 2, int Protocol = 256, int Profiles = 7);

/// <summary>某一刻读到的防火墙情况。Rules 为 null 表示读不到。</summary>
public record FirewallState(FirewallRule[] Rules, bool Off = false, bool PolicyOverrides = false)
{
    public static readonly FirewallState Unreadable = new((FirewallRule[])null);
}

/// <summary>执行结果。前六个是 0.4 起就有的退出码，含义不能改。</summary>
public static class Codes
{
    public const int Done = 0, Refused = 2, Conflict = 3, FirewallOff = 4, NotVerified = 5, Error = 10, BadArguments = 11, ClearFailed = 12, Partial = 13, NoList = 14, PlanChanged = 15, Busy = 16;

    public static string Text(int code) => code switch
    {
        Done => "完成",
        Refused => "程序不存在，或属于不能限制的系统程序",
        Conflict => "有一条同名规则属于别的程序，没有改动",
        FirewallOff => "Windows 防火墙没有全部开启（域、专用、公用），规则不会起作用。请先开启再试",
        NotVerified => "规则写进去了，但读回来核对不上，可能被安全软件或公司策略改动",
        ClearFailed => "没能删除全部规则",
        Partial => "有规则没写成功",
        NoList => "读不到应用列表",
        PlanChanged => "确认期间操作内容被改动过，已停止",
        BadArguments => "参数不对",
        Busy => "看守正在处理，请过几秒再试",
        _ => "出现意外错误",
    } + (code == Done ? "" : "（" + code + "）");
}

/// <summary>对 Windows 防火墙的读写。policy 用 dynamic，测试里可以换成模拟对象。</summary>
public static class Firewall
{
    public const string AllAddresses = "*";
    /// <summary>除本机（127.0.0.0/8、::1）以外的全部地址。</summary>
    public const string ExceptThisComputer = "0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff";
    const int Outbound = 2, AnyProtocol = 256, Block = 0, AllProfiles = 7;

    [SupportedOSPlatform("windows")] public static object Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
    [SupportedOSPlatform("windows")] public static object NewRule() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true));

    public static FirewallState Read()
    {
        if (!OperatingSystem.IsWindows()) return FirewallState.Unreadable;
        try { return Read(Policy()); } catch { return FirewallState.Unreadable; }
    }

    public static FirewallState Read(object firewall)
    {
        dynamic policy = firewall;
        var list = new List<FirewallRule>();
        foreach (dynamic r in policy.Rules)
        {
            string name = (string)r.Name;
            if (name == null || !name.StartsWith("Dukou-", StringComparison.Ordinal)) continue;
            list.Add(Snapshot(r, name));
        }
        return new FirewallState(list.ToArray(), (bool)IsOff(policy), (bool)Overridden(policy));
    }

    static FirewallRule Snapshot(dynamic r, string name) => new(name, (string)r.ApplicationName, (string)r.RemoteAddresses, (bool)r.Enabled, (int)r.Action, (int)r.Direction, (int)r.Protocol, (int)r.Profiles);

    public static bool IsOff(dynamic policy)
    {
        foreach (int profile in new[] { 1, 2, 4 }) if (!(bool)policy.FirewallEnabled[profile]) return true;
        return false;
    }

    // 1 = NET_FW_MODIFY_STATE_GP_OVERRIDE：公司策略不允许本机规则生效。
    static bool Overridden(dynamic policy) { try { return (int)policy.LocalPolicyModifyState == 1; } catch { return false; } }

    /// <summary>规则内容是否与模式一致。写入后的核对和界面上的状态用同一套标准。</summary>
    public static bool Matches(FirewallRule r, int mode) =>
        r is { Enabled: true, Action: Block, Direction: Outbound, Protocol: AnyProtocol } && (r.Profiles & AllProfiles) == AllProfiles
        && (mode == 2 ? r.Remote == AllAddresses : CoversAllButThisComputer(r.Remote));

    /// <summary>这条规则在不在、对不对。按名字直接取，不用把全部规则过一遍，看守每分钟都要问。</summary>
    public static bool Holds(object firewall, string file, int mode)
    {
        dynamic policy = firewall;
        string key = AppPaths.Key(file);
        try { FirewallRule rule = Snapshot(policy.Rules.Item(key), key); return AppPaths.Same(rule.Application, file) && Matches(rule, mode); }
        catch { return false; }
    }

    static bool CoversAllButThisComputer(string remote) =>
        !string.IsNullOrEmpty(remote) && !remote.Contains('*') && remote.Contains("0.0.0.0-126.255.255.255") && remote.Contains("128.0.0.0-255.255.255.255") && remote.Contains("::2-");

    /// <summary>写入、修复或删除一条规则。已有规则也逐项写回：只改 RemoteAddresses 的话，被停用或改成「允许」的规则永远修不好。</summary>
    public static int Write(object firewall, Func<object> create, string file, int mode, bool dry = false)
    {
        dynamic policy = firewall;
        string key = AppPaths.Key(file);
        dynamic rules = policy.Rules;
        var same = new List<object>();
        foreach (dynamic entry in rules) if ((string)entry.Name == key) same.Add(entry);
        foreach (dynamic entry in same) if (!AppPaths.Same((string)entry.ApplicationName, file)) return Codes.Conflict;
        if (mode == 0) return dry ? Codes.Done : Remove(policy, key);
        if (IsOff(policy)) return Codes.FirewallOff;
        dynamic old = same.Count == 1 ? same[0] : null;
        // 方向或协议被改过时不在原规则上改（防火墙逐项校验，可能拒绝），备好新规则后替换；同名的多条也合并成一条。
        bool replace = same.Count > 1 || old != null && ((int)old.Direction != Outbound || (int)old.Protocol != AnyProtocol);
        bool fresh = dry || old == null || replace;
        dynamic rule = fresh ? create() : old;
        if (fresh) { rule.Name = key; rule.ApplicationName = file; rule.Direction = Outbound; rule.Protocol = AnyProtocol; }
        rule.RemoteAddresses = mode == 2 ? AllAddresses : ExceptThisComputer;
        rule.Action = Block; rule.Profiles = AllProfiles; rule.Enabled = true;
        if (dry) return Matches(Snapshot(rule, key), mode) ? Codes.Done : 6;
        if (replace) { int removed = Remove(policy, key); if (removed != Codes.Done) return removed; }
        if (fresh) rules.Add(rule);
        return Matches(Snapshot(rules.Item(key), key), mode) ? Codes.Done : Codes.NotVerified;
    }

    /// <summary>删掉这个名字的全部规则。防火墙允许重名，一次只删一条。</summary>
    public static int Remove(object firewall, string key)
    {
        dynamic policy = firewall;
        for (int i = 0; i < 20; i++)
        {
            bool found = false;
            foreach (dynamic r in policy.Rules) if ((string)r.Name == key) { found = true; break; }
            if (!found) return Codes.Done;
            policy.Rules.Remove(key);
        }
        return Codes.ClearFailed;
    }
}
