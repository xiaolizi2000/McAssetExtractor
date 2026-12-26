using System.IO;

namespace McAssetExtractor.Core;

/// <summary>
/// Maps a logical asset path onto a relative path on disk.
///
/// minecraft/sounds/music/menu/ebb.ogg
///   → structure mode: sounds\music\menu\ebb.ogg
///   → flat mode:      ebb.ogg
/// </summary>
public static class PathMapper
{
    private const string NamespacePrefix = "minecraft/";

    /// <summary>
    /// Strips the namespace prefix and returns a relative path that can be appended to the
    /// output folder. Returns null for an unusable path (empty, contains "..", no file segment);
    /// the caller should log it and move on.
    /// </summary>
    public static string? ToRelativePath(string logicalPath, bool flatOutput)
    {
        if (string.IsNullOrWhiteSpace(logicalPath))
            return null;

        var path = logicalPath.Replace('\\', '/').Trim();

        // Drop a leading '/', otherwise Path.Combine would discard the output folder
        path = path.TrimStart('/');

        // Only the "minecraft/" namespace is stripped; other prefixes are kept as-is (e.g. realms/…)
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
            // Defensive: an index should never contain "..", but without this check a crafted
            // entry could write outside the output folder
            if (segments[i] is "." or "..")
                return null;

            parts[i] = SanitizeSegment(segments[i]);
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    /// <summary>
    /// Builds the final absolute path and verifies it really sits inside the output folder
    /// (a second line of defence against path traversal).
    /// </summary>
    public static string ToFullPath(string outputRoot, string relativePath)
    {
        var root = Path.GetFullPath(outputRoot);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));

        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Path escapes the output folder: {relativePath}");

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
