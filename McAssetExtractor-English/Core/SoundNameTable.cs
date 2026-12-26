using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>
/// Official localized names: reads <c>sounds.json</c> subtitle keys plus the game's own language
/// file (<c>en_us.json</c>) so a file shows up as "Block broken" instead of a folder guess.
/// Everything comes from the game itself: <c>minecraft/sounds.json</c> and
/// <c>minecraft/lang/&lt;lang&gt;.json</c> from the asset index; modern clients ship the language
/// file inside the jar, so the fallback reads it straight out of
/// <c>.minecraft/versions/*.jar</c>.
/// Display and search only — never used for the real path mapping.
/// </summary>
public sealed class SoundNameTable
{
    private readonly Dictionary<string, string> _subtitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _discs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of sound files that resolved to an official subtitle.</summary>
    public int SubtitleCount => _subtitles.Count;

    /// <summary>Number of music discs that resolved to an official track title.</summary>
    public int DiscCount => _discs.Count;

    /// <summary>Human-readable origin of the data, e.g. "index lang/en_us.json".</summary>
    public string Source { get; private init; } = string.Empty;

    public bool TryGetSubtitle(string relativePath, out string name) =>
        _subtitles.TryGetValue(relativePath, out name!);

    public bool TryGetDisc(string relativePath, out string title) =>
        _discs.TryGetValue(relativePath, out title!);

    /// <summary>Builds the table for one index; returns null when no usable data exists.</summary>
    /// <param name="index">Parsed asset index.</param>
    /// <param name="objectsDir">Local objects folder (sounds.json is read from here).</param>
    /// <param name="langCode">Language file to use — en_us for this build.</param>
    /// <param name="minecraftDir">.minecraft folder, used to look inside client jars.</param>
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
            // Names are a nicety: on any parse problem the UI falls back to folder labels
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
        // 1) Older versions keep the language file in the asset index itself
        var fromIndex = ObjectFile(index, objectsDir, $"minecraft/lang/{langCode}.json");
        if (fromIndex is not null)
            return (File.ReadAllBytes(fromIndex), $"index lang/{langCode}.json");

        // 2) Modern clients pack en_us into the jar: read just that one entry from the newest jars
        if (!Directory.Exists(minecraftDir))
            return (null, string.Empty);

        // Only the real client jar of each version (versions/<name>/<name>.jar); mods folders are noise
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

        // Pick the jar with the biggest language file — most keys, usually the newest version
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
            return (buffer.ToArray(), $"{Path.GetFileNameWithoutExtension(bestJar)} {langCode}.json");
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

            // ---- Discs: music_disc.cat -> jukebox_song.minecraft.cat ----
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

            // ---- Regular sounds: translate the subtitle key ----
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

    /// <summary>Expands a sound event into "sounds/xxx/yyy.ogg" logical paths.</summary>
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
                    ? null // forwards to another event, no file of its own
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
