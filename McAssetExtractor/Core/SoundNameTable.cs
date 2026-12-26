using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>
/// 官方本地化名称：从 <c>sounds.json</c> 的 subtitle 键 + 语言文件（如 <c>zh_cn.json</c>）解析出
/// “方块：被破坏”“猫：呼噜声”这样的名称，比按目录猜准确得多。
/// 数据来源全部来自游戏自己：asset index 里的 <c>minecraft/sounds.json</c>、
/// <c>minecraft/lang/&lt;lang&gt;.json</c>；新版客户端把语言文件打进 jar，找不到时再从
/// <c>.minecraft/versions/*.jar</c> 里读一份。
/// 只用于展示与搜索，不参与实际路径映射。
/// </summary>
public sealed class SoundNameTable
{
    private readonly Dictionary<string, string> _subtitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _discs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>能对上官方字幕的音效文件数量。</summary>
    public int SubtitleCount => _subtitles.Count;

    /// <summary>能对上官方曲名的唱片数量。</summary>
    public int DiscCount => _discs.Count;

    /// <summary>数据来源的人话描述，例如“索引 zh_cn.json”。</summary>
    public string Source { get; private init; } = string.Empty;

    public bool TryGetSubtitle(string relativePath, out string name) =>
        _subtitles.TryGetValue(relativePath, out name!);

    public bool TryGetDisc(string relativePath, out string title) =>
        _discs.TryGetValue(relativePath, out title!);

    /// <summary>
    /// 尝试为某个索引建表；没有任何可用数据时返回 null（界面就退回按目录分类）。
    /// </summary>
    /// <param name="index">已解析的 asset index。</param>
    /// <param name="objectsDir">本地 objects 目录（sounds.json 从这里读）。</param>
    /// <param name="langCode">要用的语言文件代码，中文版是 zh_cn，英文版是 en_us。</param>
    /// <param name="minecraftDir">.minecraft 目录，用于在 jar 里兜底找语言文件。</param>
    public static SoundNameTable? TryLoad(
        AssetIndex index, string objectsDir, string langCode, string minecraftDir)
    {
        try
        {
            var soundsPath = ObjectFile(index, objectsDir, "minecraft/sounds.json");
            if (soundsPath is null)
                return null;

            var (langBytes, source) = LoadLanguage(index, objectsDir, langCode, minecraftDir);
            if (langBytes is null)
                return null;

            using var sounds = JsonDocument.Parse(File.ReadAllBytes(soundsPath));
            using var lang = JsonDocument.Parse(langBytes);

            var table = new SoundNameTable { Source = source };
            table.Build(sounds.RootElement, lang.RootElement);

            return table.SubtitleCount > 0 || table.DiscCount > 0 ? table : null;
        }
        catch
        {
            // 名称只是锦上添花，解析失败就让界面退回目录分类
            return null;
        }
    }

    private static string? ObjectFile(AssetIndex index, string objectsDir, string logicalPath)
    {
        if (!index.Objects.TryGetValue(logicalPath, out var obj))
            return null;

        var path = Path.Combine(objectsDir, obj.Hash[..2], obj.Hash);
        return File.Exists(path) ? path : null;
    }

    private static (byte[]? Bytes, string Source) LoadLanguage(
        AssetIndex index, string objectsDir, string langCode, string minecraftDir)
    {
        // 1) 老版本/中文等语言：语言文件本身就在 asset index 里
        var fromIndex = ObjectFile(index, objectsDir, $"minecraft/lang/{langCode}.json");
        if (fromIndex is not null)
            return (File.ReadAllBytes(fromIndex), $"索引 lang/{langCode}.json");

        // 2) 新版客户端：en_us 之类打进 jar，挑最近的版本 jar 只读这一个条目
        if (!Directory.Exists(minecraftDir))
            return (null, string.Empty);

        // 只看每个版本目录里真正的客户端 jar（versions/<名字>/<名字>.jar），mods 里的 jar 是噪音
        var jars = Directory.GetFiles(minecraftDir, "*.jar", SearchOption.AllDirectories)
            .Where(path =>
            {
                var rel = Path.GetRelativePath(minecraftDir, path);
                var parts = rel.Split(Path.DirectorySeparatorChar);
                return parts.Length == 3 &&
                       parts[0].Equals("versions", StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(24);

        // 逐个看 jar 里的语言文件大小，挑最大的那个 —— 键最多，通常就是最新版本
        ZipArchive? bestZip = null;
        ZipArchiveEntry? bestEntry = null;
        string bestJar = string.Empty;

        try
        {
            foreach (var jar in jars)
            {
                ZipArchive? zip = null;
                try
                {
                    zip = ZipFile.OpenRead(jar);
                    var entry = zip.GetEntry($"assets/minecraft/lang/{langCode}.json");
                    if (entry is null)
                    {
                        zip.Dispose();
                        continue;
                    }

                    if (bestEntry is null || entry.Length > bestEntry.Length)
                    {
                        bestZip?.Dispose();
                        bestZip = zip;
                        bestEntry = entry;
                        bestJar = jar;
                    }
                    else
                    {
                        zip.Dispose();
                    }
                }
                catch
                {
                    zip?.Dispose();
                }
            }

            if (bestZip is null || bestEntry is null)
                return (null, string.Empty);

            using var stream = bestEntry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return (buffer.ToArray(),
                $"{Path.GetFileNameWithoutExtension(bestJar)} 的 {langCode}.json");
        }
        finally
        {
            bestZip?.Dispose();
        }
    }

    private void Build(JsonElement sounds, JsonElement lang)
    {
        foreach (var ev in sounds.EnumerateObject())
        {
            var eventName = ev.Name;

            // ---- 唱片：music_disc.cat → jukebox_song.minecraft.cat（“C418 - cat”这类官方曲名）----
            if (eventName.StartsWith("music_disc.", StringComparison.OrdinalIgnoreCase))
            {
                var id = eventName["music_disc.".Length..];
                var title = Lookup(lang, $"jukebox_song.minecraft.{id}")
                            ?? Lookup(lang, $"item.minecraft.music_disc_{id}");

                if (!string.IsNullOrEmpty(title))
                {
                    foreach (var path in SoundPaths(ev.Value))
                        _discs.TryAdd(path, title);
                }
            }

            // ---- 普通音效：subtitle 键翻成当前语言 ----
            if (!ev.Value.TryGetProperty("subtitle", out var subtitleElement) ||
                subtitleElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var subtitleKey = subtitleElement.GetString();
            if (string.IsNullOrEmpty(subtitleKey))
                continue;

            var text = Lookup(lang, subtitleKey);
            if (string.IsNullOrEmpty(text))
                continue;

            foreach (var path in SoundPaths(ev.Value))
                _subtitles.TryAdd(path, text);
        }
    }

    private static string? Lookup(JsonElement lang, string key) =>
        lang.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>把一个声音事件里引用的音效文件展开成 “sounds/xxx/yyy.ogg” 形式的逻辑路径。</summary>
    private static IEnumerable<string> SoundPaths(JsonElement soundEvent)
    {
        if (!soundEvent.TryGetProperty("sounds", out var array) ||
            array.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in array.EnumerateArray())
        {
            string? file = item.ValueKind == JsonValueKind.String
                ? item.GetString()
                : item.TryGetProperty("type", out var type) && type.GetString() == "event"
                    ? null // 只是转发到另一个事件，本身没有文件
                    : item.TryGetProperty("name", out var nameElement)
                        ? nameElement.GetString()
                        : null;

            if (string.IsNullOrWhiteSpace(file))
                continue;

            var normalized = file.Replace('\\', '/');
            if (normalized.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase))
                normalized = normalized["sounds/".Length..];
            if (normalized.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                normalized = normalized[..^".ogg".Length];

            yield return "sounds/" + normalized + ".ogg";
        }
    }
}
