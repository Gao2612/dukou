namespace Dukou;

/// <summary>地区代码与两个来源的合并判断，不联网。</summary>
public static class Regions
{
    public const string Unknown = "无法确认";

    public static bool IsCode(string s) => s is { Length: 2 } && s.All(c => c is >= 'A' and <= 'Z');

    public static string Name(string code) => code switch
    {
        "SG" => "新加坡", "JP" => "日本", "HK" => "香港", "TW" => "台湾", "US" => "美国", "KR" => "韩国", "GB" => "英国",
        "DE" => "德国", "FR" => "法国", "CA" => "加拿大", "AU" => "澳大利亚", "NL" => "荷兰", "RU" => "俄罗斯", _ => code,
    };

    /// <summary>两个来源都要有结果。只有一个有结果时带上说明返回，Ok() 因此不会通过。</summary>
    public static string Join(string ipinfo, string cloudflare)
    {
        if (ipinfo == "" && cloudflare == "") return Unknown;
        if (ipinfo == "") return cloudflare + " / ipinfo 无结果";
        if (cloudflare == "") return ipinfo + " / Cloudflare 无结果";
        return ipinfo == cloudflare ? ipinfo : ipinfo + " / " + cloudflare;
    }

    public static bool Ok(string region, string active) => IsCode(region) && region == active;

    /// <summary>给人看的写法：两位代码换成中文名，其余原样。</summary>
    public static string Describe(string region) => string.Join(" / ", (region ?? "").Split(" / ").Select(x => IsCode(x) ? Name(x) : x));
}
