using System.Text.RegularExpressions;
using System.Threading;

namespace McAssetExtractor.Core;

/// <summary>资源分类（对应界面下拉框，顺序必须一致）。</summary>
public enum AssetCategory
{
    All,      // 全部：不过滤
    Sounds,   // sounds/
    Lang,     // lang/
    Font,     // font/
    Textures, // textures/
    Other     // 其余（sounds.json、pack.mcmeta、shaders/ 等）
}

public static class AssetFilter
{
    /// <summary>
    /// 各分类的匹配关键词（逻辑路径里出现了就算命中，不区分大小写）。
    /// 注意 "sounds/" 带斜杠，因此 minecraft/sounds.json 不会被算进「声音与音乐」，
    /// 而是落到「其他」，符合直觉。
    /// </summary>
    private static readonly string[] SoundKeys = { "sounds/" };
    private static readonly string[] LangKeys = { "lang/" };
    private static readonly string[] FontKeys = { "font/" };
    private static readonly string[] TextureKeys = { "textures/" };

    public static string Describe(AssetCategory category) => category switch
    {
        AssetCategory.All => "全部资源",
        AssetCategory.Sounds => "声音与音乐 sounds/",
        AssetCategory.Lang => "语言文件 lang/",
        AssetCategory.Font => "字体 font/",
        AssetCategory.Textures => "贴图 textures/",
        _ => "其他"
    };

    /// <summary>
    /// 按分类 + 点对点路径条件筛选 asset index。
    /// </summary>
    /// <param name="category">分类；选「全部」时不做分类过滤。</param>
    /// <param name="pathFilter">
    /// 点对点过滤条件，可为空。分号（或逗号）分隔多个条件，命中任意一个即保留。
    /// 例：<c>lang/zh</c>（所有中文语言文件）、<c>lang/zh_cn;lang/zh_tw</c>、<c>*.ogg</c>、<c>sounds/music/menu</c>。
    /// 不含通配符时按子串匹配；含 <c>*</c>/<c>?</c> 时按通配符匹配（末尾自动锚定）。
    /// </param>
    /// <param name="invalidCount">索引里 hash 不合法的条目数（会被跳过）。</param>
    /// <param name="nameOf">
    /// 可选的「人话名称」解析器（如 <see cref="AssetNaming.Describe"/>）。
    /// 传入后过滤条件同时匹配路径和名称，于是可以直接搜“中文”“唱片”。
    /// </param>
    public static List<AssetEntry> Filter(
        AssetIndex index,
        AssetCategory category,
        string? pathFilter,
        out int invalidCount,
        Func<string, string>? nameOf = null,
        CancellationToken ct = default)
    {
        invalidCount = 0;
        var patterns = ParsePatterns(pathFilter);
        var result = new List<AssetEntry>(index.Objects.Count);

        foreach (var (logicalPath, obj) in index.Objects)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(logicalPath) || obj is null)
                continue;

            // 索引里分隔符统一是 '/'，但个别工具生成的索引可能用 '\'
            var normalized = logicalPath.Replace('\\', '/');

            // 1) 分类过滤
            if (!Matches(normalized, category))
                continue;

            // 2) 点对点过滤：路径 或 人话名称 命中即可（名称在需要时才计算）
            if (patterns.Count > 0)
            {
                var name = nameOf is null ? null : nameOf(normalized);
                if (!MatchesAnyPattern(normalized, name, patterns))
                    continue;
            }

            // 3) 后面的路径拼接要用 hash[..2]，hash 必须先是合法的 40 位十六进制
            var hash = obj.Hash?.Trim() ?? string.Empty;
            if (!LocalAssetIndex.IsSha1(hash))
            {
                invalidCount++;
                continue;
            }

            result.Add(new AssetEntry(normalized, hash.ToLowerInvariant()));
        }

        // 排序后输出顺序稳定，日志更好读
        result.Sort((a, b) => string.CompareOrdinal(a.LogicalPath, b.LogicalPath));
        return result;
    }

    // ==================================================================
    // 点对点过滤：把用户输入编译成「子串条件」或「通配符正则」
    // ==================================================================
    private readonly record struct PathPattern(string Text, Regex? Wildcard);

    private static readonly char[] Separators = { ';', ',', '，', '；' };

    private static List<PathPattern> ParsePatterns(string? filter)
    {
        var list = new List<PathPattern>();
        if (string.IsNullOrWhiteSpace(filter))
            return list;

        foreach (var piece in filter.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = piece.Trim().Replace('\\', '/');
            if (token.Length == 0)
                continue;

            // 允许直接粘贴带命名空间的写法（minecraft/lang/zh_cn.json）
            if (token.StartsWith("minecraft/", StringComparison.OrdinalIgnoreCase))
                token = token["minecraft/".Length..];

            token = token.TrimStart('/');
            if (token.Length == 0)
                continue;

            if (token.IndexOfAny(new[] { '*', '?' }) < 0)
            {
                list.Add(new PathPattern(token, null)); // 纯子串匹配
                continue;
            }

            // 通配符 → 正则：* 任意长度，? 单个字符；开头放开、末尾锚定，
            // 这样既能匹配路径中任意位置，也不会让 *.ogg 误命中 xxx.ogg.bak
            var regex = "^.*" + Regex.Escape(token).Replace("\\*", ".*").Replace("\\?", ".") + "$";

            list.Add(new PathPattern(token, new Regex(
                regex,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(200))));
        }

        return list;
    }

    private static bool MatchesAnyPattern(string path, string? name, List<PathPattern> patterns)
    {
        foreach (var pattern in patterns)
        {
            if (pattern.Wildcard is null)
            {
                if (path.Contains(pattern.Text, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (name is not null && name.Contains(pattern.Text, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else
            {
                if (pattern.Wildcard.IsMatch(path))
                    return true;

                if (name is not null && pattern.Wildcard.IsMatch(name))
                    return true;
            }
        }

        return false;
    }

    // ==================================================================
    // 分类过滤
    // ==================================================================
    private static bool Matches(string normalizedPath, AssetCategory category)
    {
        switch (category)
        {
            case AssetCategory.All:
                return true; // 不过滤
            case AssetCategory.Sounds:
                return ContainsAny(normalizedPath, SoundKeys);
            case AssetCategory.Lang:
                return ContainsAny(normalizedPath, LangKeys);
            case AssetCategory.Font:
                return ContainsAny(normalizedPath, FontKeys);
            case AssetCategory.Textures:
                return ContainsAny(normalizedPath, TextureKeys);
            case AssetCategory.Other:
                // 「其他」= 以上都不属于
                return !ContainsAny(normalizedPath, SoundKeys)
                       && !ContainsAny(normalizedPath, LangKeys)
                       && !ContainsAny(normalizedPath, FontKeys)
                       && !ContainsAny(normalizedPath, TextureKeys);
            default:
                return true;
        }
    }

    private static bool ContainsAny(string text, string[] keys)
    {
        foreach (var key in keys)
            if (text.Contains(key, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }
}
