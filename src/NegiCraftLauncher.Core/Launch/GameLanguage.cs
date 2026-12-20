using System.Globalization;
using System.Text.Json;

namespace NegiCraftLauncher.Core.Launch;

/// <summary>把"系统是什么语言"对到"这个版本的游戏自带哪一种"上。</summary>
public static class GameLanguage
{
    /// <summary>
    /// 这个版本的语言代码，<b>按资源索引里的原样大小写</b>（老版本写的是 <c>zh_CN</c>，新的写 <c>zh_cn</c>）。
    ///
    /// <para>不在启动器里写死一份名单：一种语言就是这个版本的资源索引（<c>assets/indexes/</c>）里的一个条目
    /// <c>minecraft/lang/zh_cn.json</c>，Mojang 每个版本都在增减。按索引现查，老版本里还没有的语言就不会被
    /// 写进 <c>options.txt</c> —— 那时候的游戏拿到认不得的代码不一定还能退回英语。</para>
    /// </summary>
    public static IReadOnlyList<string> ReadSupported(string assetIndexPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(assetIndexPath));
        if (!document.RootElement.TryGetProperty("objects", out var objects) ||
            objects.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        const string prefix = "minecraft/lang/";
        const string suffix = ".json";

        var codes = new List<string>();
        foreach (var entry in objects.EnumerateObject())
        {
            if (entry.Name.StartsWith(prefix, StringComparison.Ordinal) &&
                entry.Name.EndsWith(suffix, StringComparison.Ordinal))
            {
                codes.Add(entry.Name[prefix.Length..^suffix.Length]);
            }
        }

        return codes;
    }

    /// <returns>语言代码；对不上就 <c>null</c>（不动 <c>options.txt</c>，让游戏用它自己的默认）。</returns>
    public static string? Resolve(CultureInfo culture, IReadOnlyList<string> supported)
    {
        if (supported.Count == 0 || culture.Name.Length == 0) return null;

        // 小写 → 索引里的原样写法，比较不分大小写、写回去时仍是游戏自己的拼法。
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in supported)
        {
            table.TryAdd(code.ToLowerInvariant(), code);
        }

        string? Pick(params string[] wanted)
        {
            foreach (var candidate in wanted)
            {
                if (table.TryGetValue(candidate, out var actual)) return actual;
            }

            return null;
        }

        // zh-Hant-TW 这样最多三段：语言、文字（四字母）、地区（两字母），中间那段可有可无。
        var parts = culture.Name.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var tail = parts.Skip(1).Select(part => part.ToLowerInvariant()).ToList();
        var language = parts[0].ToLowerInvariant();
        language = LegacyNames.GetValueOrDefault(language, language);
        var script = tail.FirstOrDefault(part => part.Length == 4) ?? "";
        var region = tail.LastOrDefault(part => part.Length == 2) ?? "";

        // 中文按文字分简繁。系统只写了 zh-Hant / zh-MO 这种对不上条目的写法时，也该落到繁体；
        // 这个版本里没有繁体就退回简体 —— 对中文用户来说简体也比英语好读。
        if (language == "zh")
        {
            var traditional = script == "hant" || region is "tw" or "hk" or "mo";
            return traditional
                ? (region is "hk" or "mo" ? Pick("zh_hk", "zh_tw") : Pick("zh_tw", "zh_hk")) ?? Pick("zh_cn")
                : Pick("zh_cn", "zh_tw", "zh_hk");
        }

        // 这个版本还没有那个地区变体（老版本里没有 es_mx）就接着往下退回主变体。
        if (RegionalVariants.TryGetValue(language, out var regional) &&
            regional.Contains($"{language}_{region}") &&
            Pick($"{language}_{region}") is { } exact)
        {
            return exact;
        }

        if (PrimaryVariants.TryGetValue(language, out var primary) && Pick(primary) is { } fallback)
        {
            return fallback;
        }

        // 这个语言只有一种条目时没有歧义。挪威语有两种拼法（no / nb），得合起来数。
        string[] prefixes = language == "no" ? ["no_", "nb_"] : [language + "_"];
        var matches = table.Keys
            .Where(code => prefixes.Any(prefix => code.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        return matches.Count == 1 ? table[matches[0]] : null;
    }

    /// <summary>
    /// 同一个语言有几种条目、系统又没指明（或没对上）地区时，用的那一个。
    ///
    /// <para><c>en_us</c> 几乎不会出现在索引里：它是游戏内置的默认语言，文件在客户端 jar 里而不走资源。
    /// 所以英语系统通常是"对不上 → 不写"，而游戏默认本来就是英语，结果一样。</para>
    /// </summary>
    private static readonly Dictionary<string, string> PrimaryVariants = new(StringComparer.Ordinal)
    {
        ["en"] = "en_us",
        ["de"] = "de_de",
        ["fr"] = "fr_fr",
        ["nl"] = "nl_nl",
        ["es"] = "es_es",
        ["pt"] = "pt_br",
        ["no"] = "no_no",
        ["be"] = "be_by",
    };

    /// <summary>
    /// 只凭系统的地区代码就可以选用的地区变体。<b>这是白名单，不是"索引里有就对"</b>：同一语言下的其余条目
    /// 多半是整活方言 —— <c>en_au</c> / <c>en_ca</c> / <c>en_nz</c>（澳洲 / 加拿大 / 新西兰英语）、
    /// <c>fr_ca</c>、<c>de_ch</c>…… 系统是 en-AU 的人要的是英语，不是那一套俚语。
    /// 漏掉一条正式变体，代价只是退回主变体；认错一条，代价是把整活语言糊到用户脸上。所以只列拿得准的。
    /// </summary>
    private static readonly Dictionary<string, string[]> RegionalVariants = new(StringComparer.Ordinal)
    {
        ["en"] = ["en_gb"],
        ["es"] = ["es_mx", "es_ar", "es_cl", "es_ec", "es_uy", "es_ve"],
        ["pt"] = ["pt_pt"],
    };

    /// <summary>旧系统上的写法：希伯来语叫 <c>iw</c>、印尼语叫 <c>in</c>，挪威语 bokmål 叫 <c>nb</c>。</summary>
    private static readonly Dictionary<string, string> LegacyNames = new(StringComparer.Ordinal)
    {
        ["iw"] = "he",
        ["in"] = "id",
        ["nb"] = "no",
    };
}
