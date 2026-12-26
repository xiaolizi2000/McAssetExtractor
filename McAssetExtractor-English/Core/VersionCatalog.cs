using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>One entry of the version combo: either a local index file or an online version.</summary>
public sealed record VersionChoice(string Label, string? LocalPath, string? VersionUrl, string VersionId)
{
    // 让下拉框的展示、键盘前缀搜索和辅助功能名称都用 Label（否则会显示成记录类型的默认字符串）
    public override string ToString() => Label;
}

/// <summary>Result of resolving an index: local path, a status line, and whether it was downloaded now.</summary>
public sealed record EnsureIndexResult(string Path, string Message, bool Downloaded);

/// <summary>
/// Version catalog: scans the local .minecraft\assets\indexes folder, can pull the official
/// release manifest from Mojang, and downloads a version's asset index (cached in the tool's
/// own folder so the user's .minecraft stays untouched).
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

    /// <summary>True once the online manifest has been fetched (so it is not requested twice).</summary>
    public bool RemoteLoaded { get; private set; }

    public IReadOnlyList<VersionChoice> Remote => _remote;

    /// <summary>Scans the local index folder, newest first.</summary>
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
            list.Add(new VersionChoice($"Index {id} (local)", file.FullName, null, id));
        }

        return list;
    }

    /// <summary>
    /// Maps an asset index id back to a game version by reading the installed version JSONs
    /// (<c>assetIndex.id</c>). Several folders can share one index (modpacks, loaders, LabyMod),
    /// so a plain version number like 1.21.4 wins over "1.21.11-Fabric 0.20.1".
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
                        // Broken version JSON: skip it
                    }
                }
            }

            if (matches.Count == 0)
                return null;

            // One index is often shared by several folders (loaders, modpacks, LabyMod…),
            // so pull a plain version out of each name: 26.4-NeoForge_… -> 26.4, LabyMod-4-26.4.1-… -> 26.4.1,
            // then keep the shortest one.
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

    /// <summary>Pulls a version number out of a folder name, or returns null when there is none.</summary>
    private static string? PlainVersionOf(string folderName)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(folderName, @"^\d+(\.\d+)*$"))
            return folderName;

        var match = System.Text.RegularExpressions.Regex.Match(folderName, @"\d+(\.\d+)+");
        return match.Success ? match.Value : null;
    }

    /// <summary>Fetches the official manifest, keeping release versions only (snapshots often mismatch).</summary>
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

            list.Add(new VersionChoice($"{id} (online)", null, url, id!));
        }

        _remote = list;
        RemoteLoaded = true;
        return list.Count;
    }

    /// <summary>Local indexes first, then online versions - the full combo list.</summary>
    public List<VersionChoice> BuildList()
    {
        var all = new List<VersionChoice>();
        all.AddRange(ScanLocal());
        all.AddRange(_remote);
        return all;
    }

    /// <summary>
    /// Makes sure a usable asset index file exists for the chosen version:
    /// 1) already in .minecraft → use it; 2) cached by this tool → use it; 3) download from assetIndex.url.
    /// </summary>
    public async Task<EnsureIndexResult> EnsureIndexAsync(VersionChoice choice, CancellationToken ct = default)
    {
        if (choice.VersionUrl is null)
        {
            if (choice.LocalPath is not null)
                return new EnsureIndexResult(choice.LocalPath, $"Using local index {choice.VersionId}", false);

            throw new InvalidOperationException("This entry has neither a local file nor a download URL.");
        }

        var versionJson = await GetStringWithFallbackAsync(choice.VersionUrl, choice.VersionUrl, ct);
        using var doc = JsonDocument.Parse(versionJson);

        if (!doc.RootElement.TryGetProperty("assetIndex", out var assetIndex))
            throw new InvalidOperationException(
                "This version has no asset index (pre-1.6 versions use the resources folder).");

        var indexId = assetIndex.TryGetProperty("id", out var idElement) && idElement.GetString() is { Length: > 0 } id
            ? id
            : choice.VersionId;

        var indexUrl = assetIndex.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;

        // 1) Already present in the user's .minecraft
        var localPath = System.IO.Path.Combine(_indexesDir, indexId + ".json");
        if (File.Exists(localPath))
            return new EnsureIndexResult(localPath, $"{choice.VersionId} uses existing local index {indexId}", false);

        // 2) Cached by this tool earlier
        Directory.CreateDirectory(_cacheDir);
        var cachedPath = System.IO.Path.Combine(_cacheDir, indexId + ".json");
        if (File.Exists(cachedPath))
            return new EnsureIndexResult(cachedPath, $"{choice.VersionId} uses cached index {indexId}", false);

        // 3) Download the index itself (usually a few hundred KB)
        if (string.IsNullOrEmpty(indexUrl))
            throw new InvalidOperationException("The version JSON has no asset index URL.");

        var indexJson = await GetStringWithFallbackAsync(indexUrl!, indexUrl!, ct);
        await File.WriteAllTextAsync(cachedPath, indexJson, ct);

        var kb = new FileInfo(cachedPath).Length / 1024.0;
        return new EnsureIndexResult(
            cachedPath,
            $"{choice.VersionId} index downloaded and cached: {indexId} ({kb:0.#} KB)",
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

