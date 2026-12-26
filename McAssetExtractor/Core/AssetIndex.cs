using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace McAssetExtractor.Core;

/// <summary>
/// asset index JSON 中 objects 字典的单个值：{ "hash": "…", "size": 12345 }
/// </summary>
public sealed class AssetObject
{
    [JsonPropertyName("hash")]
    public string Hash { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>
/// asset index JSON 的顶层结构（只取 id 和 objects，其余字段反序列化时自动忽略）。
/// </summary>
public sealed class AssetIndex
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>逻辑路径（如 minecraft/sounds/music/menu/ebb.ogg） → { hash, size }</summary>
    [JsonPropertyName("objects")]
    public Dictionary<string, AssetObject> Objects { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 一条待提取记录：逻辑路径 + 已校验过的 40 位 SHA-1。
/// </summary>
public sealed record AssetEntry(string LogicalPath, string Hash)
{
    /// <summary>哈希前两位：既是 objects 下的子目录名，也是下载 URL 的路径段。</summary>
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
    /// 异步读取并解析 asset index。完整索引有几 MB 到几十 MB，
    /// 这里用流式反序列化，避免先把整个文件读成一个大字符串。
    /// </summary>
    public static async Task<AssetIndex> LoadAsync(string indexPath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);

        var index = await JsonSerializer.DeserializeAsync<AssetIndex>(stream, Options, ct)
                    ?? throw new InvalidDataException("JSON 内容为空或格式不正确。");

        index.Objects ??= new Dictionary<string, AssetObject>(StringComparer.Ordinal);
        return index;
    }
}
