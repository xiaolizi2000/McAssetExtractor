using System.IO;
using System.Threading;

namespace McAssetExtractor.Core;

/// <summary>
/// Hash index of the local objects folder.
///
/// Minecraft stores assets as objects/&lt;first-2-chars-of-hash&gt;/&lt;full-hash&gt; with no extension.
/// Calling File.Exists for every entry would mean thousands of disk hits, so the folder is
/// walked once at the start of a run and every file name (= full hash) goes into a HashSet.
/// After that, each lookup is an O(1) in-memory check.
/// </summary>
public sealed class LocalAssetIndex
{
    // Hashes are hex; OrdinalIgnoreCase is the safer comparison (Windows file names ignore case)
    private readonly HashSet<string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _hashes.Count;

    public bool Contains(string hash) => _hashes.Contains(hash);

    /// <summary>Synchronous scan — call it from Task.Run so the UI thread stays free.</summary>
    public static LocalAssetIndex Scan(string objectsDir, CancellationToken ct = default)
    {
        var index = new LocalAssetIndex();

        if (!Directory.Exists(objectsDir))
            throw new DirectoryNotFoundException($"The objects folder does not exist: {objectsDir}");

        // Only walk two-character hex sub-folders; "indexes", "log_configs" and friends are skipped
        foreach (var subDir in Directory.EnumerateDirectories(objectsDir))
        {
            ct.ThrowIfCancellationRequested();

            var dirName = Path.GetFileName(subDir);
            if (dirName.Length != 2 || !IsHexPair(dirName))
                continue;

            foreach (var file in Directory.EnumerateFiles(subDir))
            {
                var name = Path.GetFileName(file);
                if (IsSha1(name))
                    index._hashes.Add(name);
            }
        }

        return index;
    }

    private static bool IsHexPair(string s) => IsHexChar(s[0]) && IsHexChar(s[1]);

    private static bool IsHexChar(char c) =>
        c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    /// <summary>True when the string is a valid 40-character hexadecimal SHA-1.</summary>
    public static bool IsSha1(string s)
    {
        if (s.Length != 40)
            return false;

        foreach (var c in s)
            if (!IsHexChar(c))
                return false;

        return true;
    }
}
