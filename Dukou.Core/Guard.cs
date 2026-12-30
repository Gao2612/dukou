namespace Dukou;

/// <summary>Guard 需要从系统拿的东西。界面程序给真的，测试给假的。</summary>
public interface IHost
{
    /// <summary>以管理员身份执行，返回退出码。用户在管理员窗口点「否」时抛 <see cref="OperationCanceledException"/>。</summary>
    Task<int> Elevate(Plan plan);
    FirewallState ReadFirewall();
    string[] RunningPrograms();
    Task<RegionResult> Region(Settings settings, bool fresh);
    Task<string> CoreVersion();
    /// <summary>后台看守的名单和记录；没装看守时是 null。</summary>
    WatchState ReadWatch() => null;
}

/// <summary>一次操作的结果。Declined 表示用户没有同意管理员确认。</summary>
public record Outcome(bool Ok, string Text, bool Declined = false);

public record CheckResult(string Region, string Core, bool Ok, DateTime At);

/// <summary>
/// 渡口的全部状态和操作：应用列表、暂停、到期、撤销、核对。不碰界面，所以能在测试里从头走到尾。
/// 需要管理员权限的操作一次只做一个，每次操作无论改几条规则都只弹一次管理员窗口。
/// </summary>
public sealed class Guard
{
    readonly DataFiles files;
    readonly IHost host;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly HashSet<AppRule> expiryAsked = [];
    readonly List<string> startup = [];
    bool resumeAsked;
    long? silentSince, staleSince, seen;
    string lastRegion = "";
    HashSet<string> uncovered = [];
    Dictionary<AppRule, string[]> targets = [];

    record UndoStep(string File, int Mode, bool ExitOnFault, long ExpiresAt);
    UndoStep undo;

    public Settings Settings { get; }
    public ActivityLog Log { get; }
    public List<AppRule> Items { get; }
    public FirewallState State { get; private set; } = FirewallState.Unreadable;
    public string[] Running { get; private set; } = [];
    public FaultTracker Faults { get; } = new();
    public CheckResult Last { get; private set; }
    public bool FirstRun { get; }
    /// <summary>后台看守的情况；null 表示没装。</summary>
    public WatchState Watch { get; private set; }
    /// <summary>记录连着多少毫秒是旧的，才算看守停了。</summary>
    public int SilentLimit { get; set; } = 120000;
    /// <summary>看守装了而且在跑：到点恢复、到期解除、规则补回都归它，渡口不用再弹管理员窗口。</summary>
    public bool Watched => Watch != null && staleSince == null;
    /// <summary>看守的情况，一句标题加一句说明。</summary>
    public (Health Health, string Title, string Text) WatchSummary(DateTime utc)
    {
        if (Watch == null) return (Health.None, "没有后台看守", "渡口开着才会到点恢复");
        var age = TimeSpan.FromTicks(Math.Max(0, utc.Ticks - Watch.Status.LastRun));
        string when = Watch.Status.LastRun == 0 ? "还没有跑过" : (age.TotalMinutes < 2 ? "刚刚" : age.TotalMinutes < 60 ? (int)age.TotalMinutes + " 分钟前" : new DateTime(Watch.Status.LastRun, DateTimeKind.Utc).ToLocalTime().ToString("M 月 d 日 HH:mm")) + "看过";
        if (!Watched) return (Health.Bad, "后台看守停了", when);
        if (!Watch.Fresh(utc)) return (Health.Waiting, "正在等后台看守", when);
        return Watch.Status.Problem == Codes.Done ? (Health.Good, "后台看守正常", when) : (Health.Bad, "看守遇到问题", Codes.Text(Watch.Status.Problem));
    }
    public bool Busy => gate.CurrentCount == 0;
    public bool CanUndo => undo != null && Find(undo.File) != null;
    /// <summary>启动时发现的问题，要让用户看到。</summary>
    public IReadOnlyList<string> StartupProblems => startup;

    public Guard(DataFiles files, IHost host)
    {
        this.files = files;
        this.host = host;
        Settings = Settings.Load(files, out var problem);
        if (problem != null) startup.Add(problem);
        Log = new ActivityLog(files, () => Settings.LogMaxBytes);
        var items = RuleStore.Load(files, () => host.ReadFirewall().Rules ?? [], out problem);
        if (problem != null) startup.Add(problem);
        FirstRun = items == null;
        Items = items ?? [];
        foreach (var text in startup) Log.Add(text);
        ReadWatch();
    }

    /// <summary>电脑刚从睡眠醒来时记录一定是旧的，所以要连着两分钟没动静才算看守停了。</summary>
    void ReadWatch()
    {
        Watch = host.ReadWatch();
        if (Watch == null || Watch.Fresh(DateTime.UtcNow)) { silentSince = staleSince = null; return; }
        silentSince ??= Environment.TickCount64;
        if (staleSince == null && Environment.TickCount64 - silentSince >= SilentLimit) { staleSince = silentSince; Log.Add("后台看守停了，先由渡口自己处理"); }
    }

    public AppRule Find(string file) => Items.FirstOrDefault(x => AppPaths.Same(x.File, file)) ?? Items.FirstOrDefault(x => AppPaths.SameApp(x.File, file));
    /// <summary>应用实际用到的全部路径。查目录和注册表要读盘，每次核对时算一遍存着。</summary>
    public string[] Targets(AppRule item) => targets.TryGetValue(item, out var known) ? known : targets[item] = AppPaths.Family(item.File, Running);
    string[] Usable(AppRule item) => Targets(item).Where(x => File.Exists(x) && AppPaths.Allowed(x)).ToArray();
    public RuleCheck Check(AppRule item) => item == null ? Audit.Check(null, [], State, false) : Audit.Check(item, Targets(item), State, Settings.Paused);
    public FirewallRule[] Orphans => Audit.Orphans(Items, State);

    /// <summary>重新读防火墙和运行中的程序。读全部规则要几百毫秒，放到后台线程。</summary>
    public async Task Reload()
    {
        var items = Items.ToArray();
        (State, Running, targets) = await Task.Run(() =>
        {
            var running = host.RunningPrograms();
            return (host.ReadFirewall(), running, items.ToDictionary(x => x, x => AppPaths.Family(x.File, running)));
        });
        ReadWatch();
    }

    public AppRule Add(string file)
    {
        var item = Find(file);
        if (item != null) return item;
        item = new AppRule { File = file };
        Items.Add(item);
        Save();
        return item;
    }

    /// <summary>开关专用线路。不动防火墙，所以不用管理员权限。</summary>
    public Outcome UseEntry(AppRule item, bool on)
    {
        if (on && item.Mode != 1) return new(false, "先把它设成「限制直连」，不然它能绕开专用线路");
        if (item.UseEntry == on) return new(true, "");
        item.UseEntry = on;
        if (TrySave() is { } problem) { item.UseEntry = !on; return new(false, "没能保存：" + problem); }
        Log.Add(item.Name + (on ? " · 改走专用线路" : " · 不再走专用线路"));
        return new(true, on ? item.Name + " 改走专用线路" : item.Name + " 回到平常的 Clash 线路");
    }

    void Save() => RuleStore.Save(files, Items);

    public string SetRegion(string code)
    {
        if (!Settings.ExpectedRegions.Contains(code) || code == Settings.ActiveRegion) return null;
        Settings.ActiveRegion = code;
        Faults.Reset();
        Log.Add("允许地区 · " + Regions.Name(code) + " (" + code + ")");
        return TrySaveSettings();
    }

    string TrySaveSettings()
    {
        try { Settings.Save(files); return null; }
        catch (Exception e) { Log.Add("设置没能保存，失败原因：" + e.Message); return "设置没能保存：" + e.Message; }
    }

    // ---- 需要管理员权限的操作 ----

    async Task<Outcome> Exclusive(Func<Task<Outcome>> work)
    {
        if (!gate.Wait(0)) return new(false, "上一步还没做完，请先处理管理员窗口");
        try { return await work(); }
        catch (OperationCanceledException) { return new(false, "没有通过管理员确认，什么都没改", true); }
        catch (Exception e) { Log.Add("操作出错：" + e.Message); return new(false, e.Message); }
        finally { gate.Release(); }
    }

    /// <summary>执行计划并重新读一遍防火墙，这样界面显示的始终是实际情况。</summary>
    async Task<int> Run(Plan plan)
    {
        if (plan.Empty) return Codes.Done;
        try { return await host.Elevate(plan); } finally { await Reload(); }
    }

    void AddTo(Plan plan, AppRule item, int mode, long expiresAt = 0)
    {
        var usable = Usable(item);
        var keep = mode == 0 ? [] : usable.Select(AppPaths.Key).ToArray();
        if (mode != 0) foreach (var file in usable) plan.Set.Add(new() { File = file, Mode = mode, ExpiresAt = expiresAt });
        // 顺带清掉同一应用旧版本位置上的规则。
        foreach (var r in State.Rules ?? [])
            if (!keep.Contains(r.Name) && (r.Name == AppPaths.Key(item.File) || AppPaths.SameApp(item.File, r.Application)) && !plan.Remove.Contains(r.Name)) plan.Remove.Add(r.Name);
        // 看守的名单里也要拿掉，不然它会把规则补回来。
        foreach (var name in (Watch?.For(item) ?? []).Select(x => AppPaths.Key(x.File))) if (!keep.Contains(name) && !plan.Remove.Contains(name)) plan.Remove.Add(name);
        // 读不到防火墙时不知道有没有规则，解除时照名字删一遍，不存在也不算错。
        if (mode == 0 && State.Rules == null) foreach (var file in Targets(item)) plan.Remove.Add(AppPaths.Key(file));
    }

    public Task<Outcome> Apply(AppRule item, int mode, bool exitOnFault, long expiresAt) => Exclusive(async () =>
    {
        var before = new UndoStep(item.File, item.Mode, item.ExitOnFault, item.ExpiresAt);
        var outcome = await Change(item, mode, exitOnFault, expiresAt);
        if (outcome.Ok) undo = before;
        return outcome;
    });

    public Task<Outcome> Undo() => Exclusive(async () =>
    {
        var step = undo;
        var item = step == null ? null : Find(step.File);
        if (item == null) { undo = null; return new(false, "没有可以撤销的操作"); }
        var outcome = await Change(item, step.Mode, step.ExitOnFault, step.ExpiresAt);
        if (outcome.Ok) { undo = null; outcome = outcome with { Text = "已撤销，" + item.Name + " 现在是「" + item.ModeName + "」" }; Log.Add(item.Name + " · 已撤销为 " + item.ModeName); }
        return outcome;
    });

    async Task<Outcome> Change(AppRule item, int mode, bool exitOnFault, long expiresAt)
    {
        if (mode != 0 && Usable(item).Length == 0) return new(false, "程序已不存在，或者不允许限制");
        // 装了看守时，暂停中的改动也要记进它的名单，不然到点恢复的是改之前的样子。
        if (!Settings.Paused || Watch != null)
        {
            await Reload();
            var plan = new Plan();
            AddTo(plan, item, mode, expiresAt);
            int code = await Run(plan);
            if (code != Codes.Done) return new(false, "没有改成：" + Codes.Text(code));
        }
        item.Mode = mode;
        item.ExitOnFault = mode == 1 && exitOnFault;
        if (mode != 1) item.UseEntry = false;
        item.ExpiresAt = mode == 0 ? 0 : expiresAt;
        expiryAsked.Remove(item);
        Faults.Reset();
        Log.Add(item.Name + " · " + item.ModeName + (item.ExpiresAt == 0 ? "" : " · " + Expiry.Text(item.ExpiresAt)));
        string saved = TrySave();
        if (saved != null) return new(false, "防火墙已经改了，但应用列表没能保存：" + saved);
        return new(true, Settings.Paused ? "已记下。现在是暂停中，恢复限制时一起生效" : mode == 0 ? "已取消限制" : "已生效。重新打开这个应用，已连上的旧连接才会断开");
    }

    string TrySave() { try { Save(); return null; } catch (Exception e) { return e.Message; } }

    public Task<Outcome> Remove(AppRule item) => Exclusive(async () =>
    {
        await Reload();
        var plan = new Plan();
        AddTo(plan, item, 0);
        int code = await Run(plan);
        if (code != Codes.Done) return new(false, "没有移除：" + Codes.Text(code));
        Items.Remove(item);
        if (undo != null && AppPaths.Same(undo.File, item.File)) undo = null;
        Save();
        Log.Add(item.Name + " · 已移除" + (plan.Remove.Count > 0 ? "并清除规则" : ""));
        return new(true, "已移除 " + item.Name);
    });

    public Task<Outcome> CleanOrphans() => Exclusive(async () =>
    {
        await Reload();
        var orphans = Orphans;
        // 只删得了渡口自己格式的名字；别人手动建的、名字碰巧以 Dukou- 开头的不碰。
        var plan = new Plan { Remove = orphans.Select(r => r.Name).Where(AppPaths.IsKey).Distinct().ToList() };
        int code = await Run(plan);
        if (code != Codes.Done) return new(false, "残留规则没有清完：" + Codes.Text(code));
        int skipped = orphans.Count(r => !AppPaths.IsKey(r.Name));
        Log.Add("已清理残留规则 " + plan.Remove.Count + " 条");
        return new(true, "已清理 " + plan.Remove.Count + " 条" + (skipped > 0 ? "，另有 " + skipped + " 条不是渡口建的，没有动" : ""));
    });

    public Task<Outcome> Pause(int minutes) => Exclusive(async () =>
    {
        // 先记下再删规则：反过来的话，中途退出就没人知道要恢复。
        long before = Settings.PauseUntil;
        Settings.PauseUntil = DateTime.Now.AddMinutes(minutes).Ticks;
        string saved = TrySaveSettings();
        if (saved != null) { Settings.PauseUntil = before; return new(false, "没有暂停。" + saved); }
        int code = -1;
        try { code = await Run(new Plan { Clear = true, PauseUntil = Settings.PauseUntil }); }
        finally { if (code != Codes.Done) { Settings.PauseUntil = before; TrySaveSettings(); } }
        if (code != Codes.Done) return new(false, "没有暂停：" + Codes.Text(code));
        resumeAsked = false;
        Log.Add("已暂停全部限制 · " + minutes + " 分钟");
        return new(true, "已暂停到 " + new DateTime(Settings.PauseUntil).ToString("HH:mm"));
    });

    public Task<Outcome> Resume() => Exclusive(() => ResumeCore(true));

    async Task<Outcome> ResumeCore(bool byUser)
    {
        await Reload();
        var plan = new Plan { Resume = Watch != null };
        var expired = Items.Where(x => x.Mode != 0 && Expiry.Passed(x.ExpiresAt)).ToArray();
        foreach (var item in Items.Except(expired).Where(x => x.Mode != 0)) AddTo(plan, item, item.Mode, item.ExpiresAt);
        foreach (var item in expired) AddTo(plan, item, 0);
        int code = await Run(plan);
        if (code != Codes.Done) return new(false, "限制没有全部恢复：" + Codes.Text(code));
        foreach (var item in expired) { Release(item); Log.Add(item.Name + " · 临时规则在暂停期间到期，已恢复跟随系统"); }
        if (expired.Length > 0) Save();
        Settings.PauseUntil = 0;
        string saved = TrySaveSettings();
        Log.Add(byUser ? "已恢复全部限制" : "暂停到期 · 已自动恢复限制");
        return saved == null ? new(true, "已恢复全部限制") : new(false, "限制已恢复，但" + saved);
    }

    void Release(AppRule item)
    {
        item.Mode = 0; item.ExitOnFault = item.UseEntry = false; item.ExpiresAt = 0;
        expiryAsked.Remove(item);
    }

    // ---- 定时要做的事 ----

    /// <summary>
    /// 处理到点的暂停和临时规则。返回要弹给用户看的提醒。
    /// 每件事每次运行只请求一次管理员权限；没成就留着提示，等用户处理或下次打开。
    /// </summary>
    public async Task<string[]> Due()
    {
        Follow();
        if (Watched) return [];
        var notices = new List<string>();
        if (Settings.Paused && DateTime.Now.Ticks >= Settings.PauseUntil && !resumeAsked && !Busy)
        {
            resumeAsked = true;
            var outcome = await Exclusive(() => ResumeCore(false));
            if (!outcome.Ok) { Log.Add("暂停到期 · 未能自动恢复限制：" + outcome.Text); notices.Add("暂停已到点，但限制还没恢复。请打开渡口点「恢复限制」。"); }
        }
        var expired = Items.Where(x => x.Mode != 0 && Expiry.Passed(x.ExpiresAt) && !expiryAsked.Contains(x)).ToArray();
        if (expired.Length > 0 && !Busy)
        {
            foreach (var item in expired) expiryAsked.Add(item);
            var outcome = await Exclusive(async () =>
            {
                var plan = new Plan();
                if (!Settings.Paused) { await Reload(); foreach (var item in expired) AddTo(plan, item, 0); }
                int code = await Run(plan);
                if (code != Codes.Done) return new(false, Codes.Text(code));
                foreach (var item in expired) { Release(item); Log.Add(item.Name + " · 临时规则到期，已恢复跟随系统"); }
                Save();
                return new(true, "");
            });
            if (!outcome.Ok)
            {
                string names = string.Join("、", expired.Select(x => x.Name));
                Log.Add(names + " · 临时规则到期，未能解除：" + outcome.Text);
                notices.Add(names + " 的临时规则已到期，但还没解除。请在渡口选「跟随系统」再点「应用」。");
            }
        }
        return [.. notices];
    }

    /// <summary>看守已经做完的事，照着更新应用列表和暂停记录。</summary>
    void Follow()
    {
        if (Busy) return;
        ReadWatch();
        if (Watch == null) return;
        // 到期和恢复下面另有记录，这里只记补规则。渡口没开着时补的，在看守的记录里看。
        var newest = Watch.Status.Events.Select(x => x.At).DefaultIfEmpty().Max();
        foreach (var name in Watch.Status.Events.Where(x => seen != null && x.At > seen && x.What == WatchStatus.Refilled).Select(x => ProgramNames.Of(x.File)).Distinct()) Log.Add(name + " · 规则不见了或被改过，看守已补回");
        seen = newest;
        var done = Items.Where(x => x.Mode != 0 && Expiry.Passed(x.ExpiresAt) && !Watch.For(x).Any()).ToArray();
        foreach (var item in done) { Release(item); Log.Add(item.Name + " · 临时规则到期，看守已解除限制"); }
        if (done.Length > 0 && TrySave() is { } problem) Log.Add("应用列表没能保存，失败原因：" + problem);
        if (!Settings.Paused || Watch.List.Paused) return;
        Settings.PauseUntil = 0;
        TrySaveSettings();
        Log.Add("暂停到期 · 看守已恢复全部限制");
    }

    /// <summary>核对规则，返回新出现的「程序更新后没管到」提醒；同一应用在补上之前只提醒一次。</summary>
    public async Task<string[]> Reconcile()
    {
        await Reload();
        var now = Items.Where(x => x.Mode != 0 && Check(x).Short == "更新后没管到").Select(x => x.Name).ToHashSet();
        var fresh = now.Except(uncovered).ToArray();
        uncovered = now;
        foreach (var name in fresh) Log.Add(name + " · 更新后换了位置，新位置没管到");
        return fresh.Select(name => name + " 更新后换了位置，新位置还没限制。请打开渡口点「应用」补上。").ToArray();
    }

    /// <summary>查一次出口。返回 (结果, 是否刚好连续两次异常)。打开应用前的那次检查 count 传 false，不计入连续异常。</summary>
    public async Task<(CheckResult Result, bool Tripped)> Probe(bool fresh = false, bool count = true)
    {
        var version = host.CoreVersion();
        var region = await host.Region(Settings, fresh);
        bool ok = Regions.Ok(region.Region, Settings.ActiveRegion);
        Last = new(region.Region, await version, ok, DateTime.Now);
        if (lastRegion != region.Region) { Log.Add("代理出口 · " + Regions.Describe(region.Region)); lastRegion = region.Region; }
        return (Last, count && Faults.Report(ok));
    }

    /// <summary>现在应该请求退出的应用。暂停期间用户说了算，一个也不请求。走专用线路的应用看的是线路，不看平常的出口。</summary>
    public IEnumerable<AppRule> ToClose() => Faults.Tripped && !Settings.Paused ? Items.Where(x => x.ExitOnFault && x.Mode == 1 && !x.UseEntry) : [];

    /// <summary>关掉渡口后会没人管的事；没有就返回 null。</summary>
    public string ExitWarning()
    {
        var reasons = new List<string>();
        if (Settings.Paused && !Watched) reasons.Add("现在是暂停中，关掉渡口后到点也不会恢复限制，要等下次打开");
        if (Settings.Paused && Watched && Items.Any(x => x.UseEntry && x.Mode == 1)) reasons.Add("现在是暂停中，到点会恢复限制，但专用线路要等下次打开渡口才会接上");
        if (!Watched && Items.Any(x => x.Mode != 0 && x.ExpiresAt > 0)) reasons.Add("有临时规则，到期后要等下次打开渡口才会解除");
        if (Items.Any(x => x.Mode == 1 && x.ExitOnFault)) reasons.Add("出口异常时不会再请应用退出");
        return reasons.Count == 0 ? null : string.Join("；\n", reasons) + "。" + (Settings.Paused ? "" : "\n\n防火墙里的规则仍然生效。") + "\n\n继续退出？";
    }
}
