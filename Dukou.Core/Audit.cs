namespace Dukou;

public enum Health { None, Good, Waiting, Bad }

/// <summary>一个应用的规则是否真的在起作用。Short 给列表和状态行，Text 说明原因和怎么办。</summary>
public record RuleCheck(Health Health, string Short, string Text);

public static class Audit
{
    /// <summary>targets 是这个应用实际用到的全部路径，见 <see cref="AppPaths.Family"/>。</summary>
    public static RuleCheck Check(AppRule item, string[] targets, FirewallState state, bool paused, Func<string, bool> exists = null)
    {
        exists ??= File.Exists;
        if (item == null) return new(Health.None, "", "");
        if (state.Rules == null) return new(Health.Waiting, "读不到", "读不到本机防火墙，暂时没法核对");
        var own = state.Rules.Where(r => targets.Any(t => AppPaths.Key(t) == r.Name) || AppPaths.SameApp(item.File, r.Application)).ToArray();
        if (item.Mode == 0)
            return own.Length == 0 ? new(Health.None, "未限制", "没有限制")
                : new(Health.Bad, "有残留", "防火墙里还留着它的规则，仍在限制它。选「跟随系统」再点「应用」可以清掉");
        if (paused) return new(Health.Waiting, "已暂停", "全部限制暂停中，恢复后重新生效");
        var present = targets.Where(exists).ToArray();
        if (present.Length == 0)
            return new(Health.Bad, "程序不在", own.Length == 0 ? "程序已不存在，可以从列表移除" : "程序已不存在，移除时会一起清掉它的规则");
        if (state.Off) return new(Health.Bad, "防火墙已关", "Windows 防火墙没有全部开启，规则现在不起作用");
        if (state.PolicyOverrides) return new(Health.Bad, "被策略覆盖", "公司策略不让本机防火墙规则生效");
        var missing = present.Where(t => own.All(r => r.Name != AppPaths.Key(t))).ToArray();
        if (missing.Length == present.Length) return new(Health.Bad, "规则不见了", "防火墙里找不到它的规则，点「应用」重写");
        if (missing.Length > 0) return new(Health.Bad, "更新后没管到", "程序更新后换了位置，新位置还没限制。点「应用」补上");
        if (present.Any(t => own.Where(r => r.Name == AppPaths.Key(t)).Any(r => !Firewall.Matches(r, item.Mode))))
            return new(Health.Bad, "规则被改过", "防火墙里的规则与所选不符，点「应用」修复");
        return new(Health.Good, "已生效", present.Length > 1 ? "已生效，管着 " + present.Length + " 个版本位置" : "已生效");
    }

    /// <summary>没有对应应用的渡口规则。同一应用旧版本留下的不算，它们会在下次应用时一起清掉。</summary>
    public static FirewallRule[] Orphans(IEnumerable<AppRule> items, FirewallState state) =>
        (state.Rules ?? []).Where(r => !items.Any(i => AppPaths.Key(i.File) == r.Name || AppPaths.SameApp(i.File, r.Application))).ToArray();
}

/// <summary>连续异常的计数，以及这一轮里已经请求过退出的进程，避免每次检测都打扰一遍。</summary>
public sealed class FaultTracker
{
    public const int Limit = 2;
    readonly HashSet<int> asked = [];
    public int Count { get; private set; }

    /// <summary>记一次检测结果；刚好达到上限的那次返回 true，用来只提醒一次。</summary>
    public bool Report(bool ok)
    {
        if (ok) { Reset(); return false; }
        return ++Count == Limit;
    }

    public bool Tripped => Count >= Limit;
    /// <summary>异常期间才打开的应用也会被请求，但每个进程只请求一次。</summary>
    public bool ShouldAsk(int pid) => Tripped && asked.Add(pid);
    public void Reset() { Count = 0; asked.Clear(); }
}
