using System.Text.RegularExpressions;
using System.Threading;

namespace McAssetExtractor.Core;

/// <summary>Asset categories (order must match the ComboBox in the UI).</summary>
public enum AssetCategory
{
    All,      // Everything, no filtering
    Sounds,   // sounds/
    Lang,     // lang/
    Font,     // font/
    Textures, // textures/
    Other     // Anything else (sounds.json, pack.mcmeta, shaders/ …)
}

public static class AssetFilter
{
    /// <summary>
    /// Match keywords per category (a case-insensitive substring test on the logical path).
    /// Note the trailing slash in "sounds/": minecraft/sounds.json is therefore NOT counted as
    /// "Sounds &amp; music" but falls into "Other", which is what people expect.
    /// </summary>
    private static readonly string[] SoundKeys = { "sounds/" };
    private static readonly string[] LangKeys = { "lang/" };
    private static readonly string[] FontKeys = { "font/" };
    private static readonly string[] TextureKeys = { "textures/" };

    public static string Describe(AssetCategory category) => category switch
    {
        AssetCategory.All => "all assets",
        AssetCategory.Sounds => "sounds & music (sounds/)",
        AssetCategory.Lang => "language files (lang/)",
        AssetCategory.Font => "fonts (font/)",
        AssetCategory.Textures => "textures (textures/)",
        _ => "other"
    };

    /// <summary>
    /// Filters an asset index by category plus an optional, precise path condition.
    /// </summary>
    /// <param name="category">Category; "All" applies no category filtering.</param>
    /// <param name="pathFilter">
    /// Optional target filter. Several conditions can be separated with ';' (or ','); an entry is
    /// kept when ANY condition matches. Examples: <c>lang/zh</c> (all Chinese language files),
    /// <c>lang/zh_cn;lang/zh_tw</c>, <c>*.ogg</c>, <c>sounds/music/menu</c>.
    /// Without wildcards this is a substring test; with <c>*</c>/<c>?</c> it is a wildcard match
    /// anchored at the end of the path.
    /// </param>
    /// <param name="invalidCount">Number of entries whose hash is invalid (they are skipped).</param>
    /// <param name="nameOf">
    /// Optional readable-name resolver (e.g. <see cref="AssetNaming.Describe"/>). When supplied,
    /// the search terms match the name as well as the path, so "Chinese", "disc" or "panorama"
    /// work directly.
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

            // The index uses '/' as separator, but tools occasionally emit '\'
            var normalized = logicalPath.Replace('\\', '/');

            // 1) Category
            if (!Matches(normalized, category))
                continue;

            // 2) Precise filter: match the path or the readable name (name computed on demand)
            if (patterns.Count > 0)
            {
                var name = nameOf is null ? null : nameOf(normalized);
                if (!MatchesAnyPattern(normalized, name, patterns))
                    continue;
            }

            // 3) Path building later uses hash[..2], so the hash must be valid 40-char hex
            var hash = obj.Hash?.Trim() ?? string.Empty;
            if (!LocalAssetIndex.IsSha1(hash))
            {
                invalidCount++;
                continue;
            }

            result.Add(new AssetEntry(normalized, hash.ToLowerInvariant()));
        }

        // Sorted output keeps runs reproducible and the log easier to read
        result.Sort((a, b) => string.CompareOrdinal(a.LogicalPath, b.LogicalPath));
        return result;
    }

    // ==================================================================
    // Target filter: user input compiled into substring tests or wildcard regexes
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

            // Accept a pasted path that still carries the namespace
            if (token.StartsWith("minecraft/", StringComparison.OrdinalIgnoreCase))
                token = token["minecraft/".Length..];

            token = token.TrimStart('/');
            if (token.Length == 0)
                continue;

            if (token.IndexOfAny(new[] { '*', '?' }) < 0)
            {
                list.Add(new PathPattern(token, null)); // plain substring
                continue;
            }

            // Wildcards → regex: '*' any run, '?' one character. The start is left open and the
            // end anchored, so a pattern can match anywhere in the path without letting
            // "*.ogg" also match "xxx.ogg.bak"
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
    // Category filter
    // ==================================================================
    private static bool Matches(string normalizedPath, AssetCategory category)
    {
        switch (category)
        {
            case AssetCategory.All:
                return true; // no filtering
            case AssetCategory.Sounds:
                return ContainsAny(normalizedPath, SoundKeys);
            case AssetCategory.Lang:
                return ContainsAny(normalizedPath, LangKeys);
            case AssetCategory.Font:
                return ContainsAny(normalizedPath, FontKeys);
            case AssetCategory.Textures:
                return ContainsAny(normalizedPath, TextureKeys);
            case AssetCategory.Other:
                // "Other" = matches none of the above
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
