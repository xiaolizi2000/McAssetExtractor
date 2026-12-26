using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace McAssetExtractor.Core;

/// <summary>
/// One entry of the "objects" dictionary in an asset index: { "hash": "…", "size": 12345 }
/// </summary>
public sealed class AssetObject
{
    [JsonPropertyName("hash")]
    public string Hash { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>
/// Top level of an asset index JSON. Only "id" and "objects" are needed;
/// every other field is ignored by the serializer.
/// </summary>
public sealed class AssetIndex
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>Logical path (e.g. minecraft/sounds/music/menu/ebb.ogg) → { hash, size }</summary>
    [JsonPropertyName("objects")]
    public Dictionary<string, AssetObject> Objects { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A single item to extract: logical path plus an already validated 40-char SHA-1.
/// </summary>
public sealed record AssetEntry(string LogicalPath, string Hash)
{
    /// <summary>First two hex chars: the objects sub-folder name and the first URL segment.</summary>
    public string Prefix => Hash[..2];
}

public static class AssetIndexIO
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Reads and parses an asset index asynchronously. A full index is several MB to tens of MB,
    /// so it is deserialized straight from the stream instead of being loaded into one big string.
    /// </summary>
    public static async Task<AssetIndex> LoadAsync(string indexPath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);

        var index = await JsonSerializer.DeserializeAsync<AssetIndex>(stream, Options, ct)
                    ?? throw new InvalidDataException("The JSON file is empty or malformed.");

        index.Objects ??= new Dictionary<string, AssetObject>(StringComparer.Ordinal);
        return index;
    }
}
