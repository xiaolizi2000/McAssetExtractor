using System.IO;

namespace McAssetExtractor.Core;

/// <summary>
/// 逻辑路径 → 磁盘相对路径 的映射工具。
///
/// minecraft/sounds/music/menu/ebb.ogg
///   → 结构模式：sounds\music\menu\ebb.ogg
///   → 扁平模式：ebb.ogg
/// </summary>
public static class PathMapper
{
    private const string NamespacePrefix = "minecraft/";

    /// <summary>
    /// 去掉命名空间前缀，返回可直接拼到输出目录后的相对路径。
    /// 返回 null 表示路径非法（空、含 .. 越界、没有有效文件名段），调用方应记日志跳过。
    /// </summary>
    public static string? ToRelativePath(string logicalPath, bool flatOutput)
    {
        if (string.IsNullOrWhiteSpace(logicalPath))
            return null;

        var path = logicalPath.Replace('\\', '/').Trim();

        // 去掉前导 '/'，避免 Path.Combine 时把输出目录丢掉
        path = path.TrimStart('/');

        // 只剥掉资源命名空间 "minecraft/"，其它前缀原样保留（例如 realms/…）
        if (path.StartsWith(NamespacePrefix, StringComparison.OrdinalIgnoreCase))
            path = path[NamespacePrefix.Length..];

        if (path.Length == 0)
            return null;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;

        if (flatOutput)
            return SanitizeSegment(segments[^1]);

        var parts = new string[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            // 防御性检查：索引理论上不会给出 ..，但不做校验就会被写出输出目录之外
            if (segments[i] is "." or "..")
                return null;

            parts[i] = SanitizeSegment(segments[i]);
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    /// <summary>
    /// 拼出最终绝对路径，并再次确认它确实落在输出目录内部（防目录穿越）。
    /// </summary>
    public static string ToFullPath(string outputRoot, string relativePath)
    {
        var root = Path.GetFullPath(outputRoot);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));

        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径越界：{relativePath}");

        return full;
    }

    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    private static string SanitizeSegment(string name)
    {
        if (name.Length == 0)
            return "_";

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (Array.IndexOf(InvalidChars, chars[i]) >= 0)
                chars[i] = '_';

        return new string(chars);
    }
}
