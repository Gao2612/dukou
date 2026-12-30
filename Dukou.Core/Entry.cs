namespace Dukou;

public record ProxyGroup(string Now, string[] All);
public record Connection(string Id, string Program, string Inbound, string[] Chains);
/// <summary>某一刻 Clash 的情况。Listed 为 null 表示没有渡口的应用名单，也就是脚本没装上。</summary>
public record ClashView(string Mode, IReadOnlyDictionary<string, ProxyGroup> Groups, int? Listed, Connection[] Connections);

/// <summary>专用线路要用到的控制接口。只会切换「渡口」开头的组，不碰别的。</summary>
public interface IClash
{
    Task<ClashView> Look();
    Task Choose(string group, string option);
    Task ReloadList();
    Task Disconnect(string id);
}

public enum EntryState { NoCore, NotInstalled, Outdated, WrongMode, NoNodes, Blocked, Checking, Open }

/// <summary>一个走专用线路的应用现在怎么样：几条连接在线路上，刚断开了几条走别处的。</summary>
public record EntryApp(AppRule Rule, int OnLine, int Cut);

public record EntryStatus(EntryState State, string Title, string Text, int Nodes = 0, string Node = "", EntryApp[] Apps = null)
{
    public bool Open => State == EntryState.Open;
}

/// <summary>
/// 专用线路的总闸。默认断开，核对过出口确实在允许地区才接通；地区不对立刻断开，查不到则连续两次才断开。
/// 渡口没在运行时，总闸停在最后的位置；Clash 重启后若没有记住位置，会回到断开。
/// </summary>
public sealed class Entry(DataFiles files, Func<Settings, bool, Task<RegionResult>> probe, Func<string> listFile, Action<string> log, Func<int, bool> listening = null)
{
    readonly SemaphoreSlim turn = new(1, 1);
    int unknown;
    string lastTitle = "";
    /// <summary>线路连续没接通的次数，用来决定要不要请应用退出。</summary>
    public FaultTracker Faults { get; } = new();
    public EntryStatus Status { get; private set; } = new(EntryState.Checking, "正在核对专用线路", "");

    /// <summary>该走线路的程序路径。暂停期间名单为空，应用回到平常的线路。</summary>
    public static string[] Wanted(IEnumerable<AppRule> items, Func<AppRule, string[]> targets, bool paused) =>
        paused ? [] : items.Where(x => x.UseEntry && x.Mode == 1).SelectMany(targets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>更新名单文件，内容没变就不写。返回是否写了。找不到 Clash Verge 的目录时返回 null。</summary>
    public bool? WriteList(string[] programs)
    {
        string path = listFile();
        if (path == null) return null;
        string text = EntryScript.List(programs);
        if (File.Exists(path) ? File.ReadAllText(path) == text : text == "" && !File.Exists(Installed)) return false;
        DataFiles.WriteAtomic(path, text);
        return true;
    }

    /// <summary>复制过脚本就留个记号，之后名单文件一直保持存在，免得 Clash 启动时找不到。</summary>
    string Installed => Path.Combine(files.Root, "entry-script.txt");
    /// <summary>用户最近一次复制的脚本，是不是现在该用的这一份。</summary>
    public bool CopiedCurrent(Settings settings) { try { return File.Exists(Installed) && File.ReadAllText(Installed) == EntryScript.Fingerprint(settings); } catch { return false; } }
    /// <summary>撤掉：先只清空名单，等 Clash 里的脚本也没了再删文件，免得它重新加载时报错。</summary>
    public void Forget() => Delete(Installed);
    static void Delete(string file) { try { if (file != null) File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    public void MarkCopied(Settings settings) => DataFiles.WriteAtomic(Installed, EntryScript.Fingerprint(settings));

    EntryStatus Set(EntryStatus status)
    {
        Status = status;
        Faults.Report(status.Open);
        if (status.Title != lastTitle) { log("专用线路 · " + status.Title); lastTitle = status.Title; }
        return status;
    }

    /// <summary>走一轮：核对脚本、节点、出口，决定通还是断，再看应用的连接是不是都在线路上。</summary>
    public async Task<EntryStatus> Tick(IClash clash, Settings settings, IReadOnlyList<AppRule> items, Func<AppRule, string[]> targets, bool fresh = false)
    {
        await turn.WaitAsync();
        try { return await Step(clash, settings, items, targets, fresh); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Set(new(EntryState.NoCore, "没能核对专用线路", "和 Clash 通信或写名单时出错：" + e.Message));
        }
        finally { turn.Release(); }
    }

    /// <summary>换允许地区时马上断开，不等排队的那一轮核对做完。</summary>
    public static async Task Shut(IClash clash)
    {
        try { if (clash != null) await clash.Choose(EntryScript.Gate, EntryScript.Closed); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { }
    }

    async Task<EntryStatus> Step(IClash clash, Settings settings, IReadOnlyList<AppRule> items, Func<AppRule, string[]> targets, bool fresh)
    {
        var users = settings.Paused ? [] : items.Where(x => x.UseEntry && x.Mode == 1).ToArray();
        string[] programs = Wanted(items, targets, settings.Paused);
        bool? written = WriteList(programs);
        string region = settings.ActiveRegion, name = settings.ActiveName, group = EntryScript.GroupOf(region);
        if (clash == null) return Set(new(EntryState.NoCore, "Clash 没在运行", users.Length == 0 ? "打开 Clash Verge 后，照下面三步接上。" : "走专用线路的应用现在连不上网，不会改走别处。"));

        var view = await clash.Look();
        if (view.Listed == null || !view.Groups.ContainsKey(EntryScript.Gate) || !view.Groups.ContainsKey(EntryScript.Trial))
        {
            if (users.Length == 0 && !File.Exists(Installed)) Delete(listFile());
            return Set(new(EntryState.NotInstalled, "还没接到 Clash", users.Length == 0 ? "照下面三步做一次就行。" : "脚本还没生效，选了走线路的应用现在走的是平常的 Clash 线路。"));
        }
        if (!view.Groups.TryGetValue(group, out var nodes))
            return Set(new(EntryState.Outdated, "脚本要更新一下", "候选地区改过，脚本里还没有" + name + "。请重新复制、粘贴一次。"));

        int expected = EntryScript.List(programs).Count(c => c == '\n');
        if (written == true || view.Listed != expected) 
        {
            try { await clash.ReloadList(); } catch (HttpRequestException) { } // 没加载成的话，下面按条数对不上来提示
            view = await clash.Look();
        }

        async Task Switch(string which, string to)
        {
            if (view.Groups[which].Now != to) await clash.Choose(which, to);
        }
        async Task Close()
        {
            await Switch(EntryScript.Gate, EntryScript.Closed);
            foreach (var c in view.Connections.Where(c => c.Chains.Contains(EntryScript.Gate) && !c.Chains.Contains(EntryScript.Closed))) await clash.Disconnect(c.Id);
        }

        // 换了允许地区：先断开，核对完新地区再接通。
        bool open = view.Groups[EntryScript.Gate].Now == group;
        if (!open && view.Groups[EntryScript.Gate].Now != EntryScript.Closed) await Close();

        int count = nodes.All.Count(x => x != EntryScript.Closed);
        if (count == 0)
        {
            await Close();
            return Set(new(EntryState.NoNodes, "没有" + name + "节点，线路保持断开", users.Length == 0 ? "换好订阅后会自动接通。" : "走专用线路的应用现在连不上网，不会改走别的地区。", Apps: Apps()));
        }

        await Switch(EntryScript.Trial, group);
        var result = await probe(settings, fresh);
        if (settings.ActiveRegion != region) return Set(new(EntryState.Checking, "正在换到" + settings.ActiveName, "核对过出口再接通。")); // 查的时候换了地区，这次的结果作废
        bool ok = Regions.Ok(result.Region, region);
        bool wrong = !ok && result.Region.Split(" / ").Any(x => Regions.IsCode(x) && x != region);
        unknown = ok || wrong ? 0 : unknown + 1;
        if (wrong)
        {
            await Close();
            return Set(new(EntryState.Blocked, "出口不在" + name + "，线路已断开", "现在这个节点（" + nodes.Now + "）的实际出口：" + Regions.Describe(result.Region) + "。", count, nodes.Now, Apps()));
        }
        if (!ok && (!open || unknown >= FaultTracker.Limit))
        {
            await Close();
            if (listening?.Invoke(settings.EntryPort + 1) == false)
                return Set(new(EntryState.Blocked, "入口没有打开，线路已断开", "本机端口 " + settings.EntryPort + " 或 " + (settings.EntryPort + 1) + " 可能被别的程序占用了。可以在 settings.json 里改 EntryPort，再重新复制脚本。", count, nodes.Now, Apps()));
            return Set(new(EntryState.Blocked, "核对不了出口，线路已断开", "节点可能都不通。能确认是" + name + "后会自动接通。", count, nodes.Now, Apps()));
        }
        if (ok) await Switch(EntryScript.Gate, group);

        if (!string.Equals(view.Mode, "rule", StringComparison.OrdinalIgnoreCase))
            return Set(new(EntryState.WrongMode, "Clash 不在规则模式", "全局或直连模式下，应用不会自动走专用线路。请在 Clash 里切回「规则」。", count, nodes.Now, Apps()));
        if (written == null || view.Listed != expected)
            return Set(new(EntryState.Outdated, "应用名单没有生效", written == null ? "没找到 Clash Verge 的配置目录，名单写不进去。" : "Clash 里的名单和渡口的对不上，请在 Clash Verge 里重新加载一次配置。", count, nodes.Now, Apps()));

        // 名单生效前就连着的、或者绕开线路的连接，断掉让它重连。
        var cut = new Dictionary<AppRule, int>();
        foreach (var c in view.Connections.Where(c => c.Program != "" && !c.Chains.Contains(EntryScript.Gate)))
            if (users.FirstOrDefault(u => AppPaths.SameApp(u.File, c.Program) || targets(u).Any(t => AppPaths.Same(t, c.Program))) is { } user) { await clash.Disconnect(c.Id); cut[user] = cut.GetValueOrDefault(user) + 1; }
        foreach (var (user, n) in cut) log(user.Name + " · 有 " + n + " 条连接没走专用线路，已断开让它重连");
        return Set(new(EntryState.Open, "专用线路已接通", "经" + name + "节点出去，" + (users.Length == 0 ? "还没有应用在用。" : users.Length + " 个应用在用。"), count, nodes.Now, Apps(cut)));

        EntryApp[] Apps(Dictionary<AppRule, int> cut = null) => users.Select(u => new EntryApp(u,
            view.Connections.Count(c => c.Chains.Contains(EntryScript.Gate) && (AppPaths.SameApp(u.File, c.Program) || targets(u).Any(t => AppPaths.Same(t, c.Program)))), cut?.GetValueOrDefault(u) ?? 0)).ToArray();
    }
}
