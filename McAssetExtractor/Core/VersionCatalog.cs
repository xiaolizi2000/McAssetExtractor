using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>下拉框里的一个版本条目：本地已有索引，或者需要下载索引的线上版本。</summary>
public sealed record VersionChoice(string Label, string? LocalPath, string? VersionUrl, string VersionId)
{
    // 让下拉框的展示、键盘前缀搜索和辅助功能名称都用 Label（否则会显示成记录类型的默认字符串）
    public override string ToString() => Label;
}

/// <summary>取到索引后的结果：本地路径 + 给状态栏用的一句话 + 是否本次下载的。</summary>
public sealed record EnsureIndexResult(string Path, string Message, bool Downloaded);

/// <summary>
/// 版本目录：扫描本地 .minecraft\assets\indexes，也能从 Mojang 拉取正式版清单，
/// 并按 assetIndex.url 下载某个版本的资源索引（缓存在本工具自己的目录，不动用户的 .minecraft）。
/// </summary>
public sealed class VersionCatalog
{
    private const string ManifestPrimary = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string ManifestFallback = "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json";

    private readonly HttpClient _http;
    private readonly string _indexesDir;
    private readonly string _cacheDir;
    private List<VersionChoice> _remote = new();

    public VersionCatalog(string indexesDir, string cacheDir, HttpClient? http = null)
    {
        _indexesDir = indexesDir;
        _cacheDir = cacheDir;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>线上清单是否已经拉过（拉过就不重复请求）。</summary>
    public bool RemoteLoaded { get; private set; }

    public IReadOnlyList<VersionChoice> Remote => _remote;

    /// <summary>扫描本地索引目录，按修改时间从新到旧列出。</summary>
    public List<VersionChoice> ScanLocal()
    {
        var list = new List<VersionChoice>();
        if (!Directory.Exists(_indexesDir))
            return list;

        foreach (var file in new DirectoryInfo(_indexesDir)
                     .GetFiles("*.json")
                     .OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var id = System.IO.Path.GetFileNameWithoutExtension(file.Name);
            list.Add(new VersionChoice($"索引 {id}（本地）", file.FullName, null, id));
        }

        return list;
    }

    /// <summary>拉取官方版本清单，只要正式版（快照版的资源经常和正式版不一致）。</summary>
    public async Task<int> LoadRemoteAsync(CancellationToken ct = default)
    {
        if (RemoteLoaded)
            return _remote.Count;

        var manifest = await GetStringWithFallbackAsync(ManifestPrimary, ManifestFallback, ct);
        using var doc = JsonDocument.Parse(manifest);

        var list = new List<VersionChoice>();

        foreach (var version in doc.RootElement.GetProperty("versions").EnumerateArray())
        {
            var type = version.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            if (!string.Equals(type, "release", StringComparison.OrdinalIgnoreCase))
                continue;

            var id = version.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
            var url = version.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;

            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(url))
                continue;

            list.Add(new VersionChoice($"{id}（线上）", null, url, id!));
        }

        _remote = list;
        RemoteLoaded = true;
        return list.Count;
    }

    /// <summary>
    /// 用 asset index 的 id 反查“这是哪个游戏版本”：本地已装版本的版本 JSON 里有
    /// <c>assetIndex.id</c>，对上就返回版本目录名（多个候选时取最短的，避开 "1.21.11-Fabric ..." 这种）。
    /// </summary>
    public static string? FindVersionNameForIndex(string minecraftDir, string assetIndexId)
    {
        try
        {
            var versionsDir = System.IO.Path.Combine(minecraftDir, "versions");
            if (!Directory.Exists(versionsDir))
                return null;

            var matches = new List<string>();

            foreach (var dir in Directory.GetDirectories(versionsDir))
            {
                foreach (var json in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(json));
                        if (!doc.RootElement.TryGetProperty("assetIndex", out var assetIndex) ||
                            !assetIndex.TryGetProperty("id", out var idElement))
                        {
                            continue;
                        }

                        if (string.Equals(idElement.GetString(), assetIndexId, StringComparison.OrdinalIgnoreCase))
                        {
                            matches.Add(System.IO.Path.GetFileName(dir));
                            break;
                        }
                    }
                    catch
                    {
                        // 坏掉的版本 JSON 直接跳过
                    }
                }
            }

            if (matches.Count == 0)
                return null;

            // 同一个索引可能被多个目录引用（整合包、加载器、LabyMod…），
            // 所以从目录名里挑出纯版本号：26.4-NeoForge_… → 26.4，LabyMod-4-26.4.1-… → 26.4.1，取最短的那个
            var versions = matches
                .Select(PlainVersionOf)
                .Where(v => v is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(v => v!.Length)
                .ThenBy(v => v, StringComparer.Ordinal)
                .ToList();

            if (versions.Count > 0)
                return versions[0];

            return matches.OrderBy(m => m.Length).ThenBy(m => m, StringComparer.Ordinal).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从目录名里抠出版本号：已经是纯版本号就原样返回，否则取第一段 x.y[.z]。</summary>
    private static string? PlainVersionOf(string folderName)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(folderName, @"^\d+(\.\d+)*$"))
            return folderName;

        var match = System.Text.RegularExpressions.Regex.Match(folderName, @"\d+(\.\d+)+");
        return match.Success ? match.Value : null;
    }

    /// <summary>本地索引在前、线上版本在后，合成下拉框的完整列表。</summary>
    public List<VersionChoice> BuildList()
    {
        var all = new List<VersionChoice>();
        all.AddRange(ScanLocal());
        all.AddRange(_remote);
        return all;
    }

    /// <summary>
    /// 确保某个版本有可用的 asset index 文件：
    /// 1) .minecraft 里已有 → 直接用；2) 本工具缓存里有 → 直接用；3) 按 assetIndex.url 下载并缓存。
    /// </summary>
    public async Task<EnsureIndexResult> EnsureIndexAsync(VersionChoice choice, CancellationToken ct = default)
    {
        if (choice.VersionUrl is null)
        {
            if (choice.LocalPath is not null)
                return new EnsureIndexResult(choice.LocalPath, $"使用本地索引 {choice.VersionId}", false);

            throw new InvalidOperationException("这个条目既没有本地文件也没有下载地址。");
        }

        var versionJson = await GetStringWithFallbackAsync(choice.VersionUrl, choice.VersionUrl, ct);
        using var doc = JsonDocument.Parse(versionJson);

        if (!doc.RootElement.TryGetProperty("assetIndex", out var assetIndex))
            throw new InvalidOperationException(
                "该版本没有资源索引（1.6 之前的版本使用 resources 目录，本工具无法还原）。");

        var indexId = assetIndex.TryGetProperty("id", out var idElement) && idElement.GetString() is { Length: > 0 } id
            ? id
            : choice.VersionId;

        var indexUrl = assetIndex.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;

        // 1) 用户 .minecraft 里已经下载过这个索引
        var localPath = System.IO.Path.Combine(_indexesDir, indexId + ".json");
        if (File.Exists(localPath))
            return new EnsureIndexResult(localPath, $"{choice.VersionId} 使用本地已有索引 {indexId}", false);

        // 2) 本工具之前缓存过
        Directory.CreateDirectory(_cacheDir);
        var cachedPath = System.IO.Path.Combine(_cacheDir, indexId + ".json");
        if (File.Exists(cachedPath))
            return new EnsureIndexResult(cachedPath, $"{choice.VersionId} 使用已缓存的索引 {indexId}", false);

        // 3) 下载索引本身（通常几百 KB）
        if (string.IsNullOrEmpty(indexUrl))
            throw new InvalidOperationException("版本信息里没有资源索引下载地址。");

        var indexJson = await GetStringWithFallbackAsync(indexUrl!, indexUrl!, ct);
        await File.WriteAllTextAsync(cachedPath, indexJson, ct);

        var kb = new FileInfo(cachedPath).Length / 1024.0;
        return new EnsureIndexResult(
            cachedPath,
            $"{choice.VersionId} 的索引已下载并缓存：{indexId}（{kb:0.#} KB）",
            true);
    }

    private async Task<string> GetStringWithFallbackAsync(string primary, string fallback, CancellationToken ct)
    {
        try
        {
            return await _http.GetStringAsync(primary, ct);
        }
        catch when (!string.Equals(primary, fallback, StringComparison.OrdinalIgnoreCase))
        {
            return await _http.GetStringAsync(fallback, ct);
        }
    }
}

