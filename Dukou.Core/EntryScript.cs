using System.Text.Json;
using System.Text.RegularExpressions;
namespace Dukou;

/// <summary>
/// 专用线路要加进 Clash 配置的内容。做成 Clash Verge 的「全局扩展脚本」：
/// 它在每次生成运行配置时套用，不属于订阅文件，更新或更换订阅都不会冲掉，删掉脚本就完全还原。
///
/// 加进去的东西：
/// - 两个只听本机的入口：专用入口，以及渡口自己用来核对出口的检测入口；
/// - 每个候选地区一个节点组，只收名字对得上的节点。REJECT 固定在里面：
///   Mihomo 的节点组空了默认会变成直连，有它在就只会断开；
/// - 「渡口」总闸，默认断开，由渡口核对过出口才接通；
/// - 一份应用名单（规则集），名单里的程序不管连的是哪个端口，都交给总闸。
/// </summary>
public static partial class EntryScript
{
    public const string Gate = "渡口", Trial = "渡口·检测", AppList = "渡口应用", Closed = "REJECT", ListFile = "dukou-apps.txt";
    public const int Version = 1;
    public static string GroupOf(string region) => "渡口·" + region;

    static readonly Dictionary<string, string> NodeWords = new()
    {
        ["SG"] = "新加坡|狮城|獅城|🇸🇬|Singapore", ["JP"] = "日本|东京|東京|大阪|🇯🇵|Japan|Tokyo|Osaka", ["HK"] = "香港|🇭🇰|Hong ?Kong",
        ["TW"] = "台湾|台灣|台北|🇹🇼|Taiwan", ["US"] = "美国|美國|洛杉矶|硅谷|纽约|🇺🇸|United ?States|America|USA", ["KR"] = "韩国|韓國|首尔|🇰🇷|Korea|Seoul",
        ["GB"] = "英国|英國|伦敦|🇬🇧|United ?Kingdom|London|UK", ["DE"] = "德国|德國|🇩🇪|Germany|Frankfurt", ["FR"] = "法国|法國|🇫🇷|France|Paris",
        ["CA"] = "加拿大|🇨🇦|Canada", ["AU"] = "澳大利亚|澳洲|🇦🇺|Australia|Sydney", ["NL"] = "荷兰|荷蘭|🇳🇱|Netherlands", ["RU"] = "俄罗斯|俄羅斯|🇷🇺|Russia",
    };

    /// <summary>按节点名认地区。英文缩写前后不能再连着字母，免得 plus 被当成美国。名字只用来挑候选，真正算数的是核对出口。</summary>
    public static string Filter(string region) =>
        "(?i)" + (NodeWords.TryGetValue(region, out var words) ? string.Join("|", words.Split('|').Select(Bound)) + "|" : "") + Bound(region);
    static string Bound(string word) => word.Length <= 3 && word.All(char.IsAsciiLetter) ? "(?<![a-z])" + word + "(?![a-z])" : word;

    public static string Build(Settings settings)
    {
        string regions = JsonSerializer.Serialize(settings.ExpectedRegions.Select(x => new[] { x, Filter(x) }), Plain);
        return $$"""
            // 渡口专用线路（第 {{Version}} 版）。放在 Clash Verge 的「全局扩展脚本」里。
            // 不改订阅，不改全局代理，也不动你原来的节点组。想还原，把脚本换回下面三行就行：
            //   function main(config, profileName) {
            //     return config;
            //   }
            function dukou(config) {
              const regions = {{regions}};
              const gate = "{{Gate}}", trial = "{{Trial}}", list = "{{AppList}}";
              const mine = (x) => typeof x === "string" ? x.startsWith("RULE-SET," + list + ",") : !!x && (x.name === gate || String(x.name).startsWith(gate + "·"));
              const keep = (x) => (Array.isArray(x) ? x : []).filter((y) => !mine(y));
              const local = (name, port, proxy) => ({ name, type: "mixed", listen: "127.0.0.1", port, udp: true, users: [], proxy });
              config.listeners = [local(gate, {{settings.EntryPort}}, gate), local(trial, {{settings.EntryPort + 1}}, trial), ...keep(config.listeners)];
              const names = ["{{Closed}}", ...regions.map((r) => gate + "·" + r[0])];
              config["proxy-groups"] = [
                ...keep(config["proxy-groups"]),
                { name: gate, type: "select", proxies: names },
                { name: trial, type: "select", hidden: true, proxies: names },
                ...regions.map((r) => ({
                  name: gate + "·" + r[0], type: "url-test", hidden: true, proxies: ["{{Closed}}"], "include-all": true, filter: r[1],
                  url: "https://www.gstatic.com/generate_204", "expected-status": 204, interval: 300, tolerance: 80,
                })),
              ];
              config["rule-providers"] = { ...config["rule-providers"], [list]: { type: "file", behavior: "classical", format: "text", path: "./{{ListFile}}" } };
              // 第二条管 UDP：节点不支持 UDP 时，Mihomo 会跳过第一条接着往下匹配，不拦住就漏到别的线路去了。
              config.rules = ["RULE-SET," + list + "," + gate, "RULE-SET," + list + ",{{Closed}}", ...keep(config.rules)];
              if (config["find-process-mode"] === "off") config["find-process-mode"] = "strict";
              return config;
            }

            function main(config, profileName) {
              return dukou(config);
            }

            """;
    }

    /// <summary>脚本内容的指纹。和上次复制的不一样，说明需要重新粘贴。</summary>
    public static string Fingerprint(Settings settings) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Build(settings))))[..16];

    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>应用名单，一行一条。带版本号的目录写成通配，应用更新后不用重写。</summary>
    public static string List(IEnumerable<string> files) => string.Concat(files.Select(Rule).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Select(x => x + "\n"));

    public static string Rule(string file)
    {
        if (AppPaths.Package(file) is not null)
            return "PROCESS-PATH-REGEX,^" + StoreVersion().Replace(Escape(file), "$1_[0-9.]+_") + "$";
        string folder = file[..(file.LastIndexOf('\\') + 1)], name = file[folder.Length..];
        folder = SquirrelVersion().Replace(folder, @"\");
        return "PROCESS-PATH-REGEX,^" + Escape(folder) + @"(app-[^\\]+\\)?" + Escape(name) + "$";
    }

    [GeneratedRegex(@"\\app-\d+(\.\d+)+[^\\]*\\$", RegexOptions.IgnoreCase)] private static partial Regex SquirrelVersion();
    [GeneratedRegex(@"(\\WindowsApps\\\\[^\\_]+)_[\d\\.]+_", RegexOptions.IgnoreCase)] private static partial Regex StoreVersion();

    // 逗号是规则的分隔符，# 是注释，都换成字符编码。
    static string Escape(string text) => string.Concat(text.Select(c => c is ',' or '#' or '/' ? "\\x" + ((int)c).ToString("x2") : char.IsAsciiLetterOrDigit(c) || c > 127 || c is '_' or '-' or ' ' or ':' ? c.ToString() : "\\" + c));
}
