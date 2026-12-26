using System.IO;
using System.Threading;

namespace McAssetExtractor.Core;

/// <summary>
/// 本地 objects 目录的哈希索引。
///
/// Minecraft 把资源存成 objects/&lt;hash前2位&gt;/&lt;完整hash&gt;（文件名没有扩展名）。
/// 如果对每个条目都 File.Exists，5000 多条就是 5000 多次磁盘命中；
/// 这里在任务开始时一次性遍历所有两位十六进制子目录，把「文件名 = 完整哈希」
/// 收进 HashSet，之后每条查询都是 O(1) 内存查找。
/// </summary>
public sealed class LocalAssetIndex
{
    // 十六进制，忽略大小写更稳妥（Windows 文件名本身也不区分大小写）
    private readonly HashSet<string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _hashes.Count;

    public bool Contains(string hash) => _hashes.Contains(hash);

    /// <summary>同步扫描，调用方应放进 Task.Run，避免阻塞 UI 线程。</summary>
    public static LocalAssetIndex Scan(string objectsDir, CancellationToken ct = default)
    {
        var index = new LocalAssetIndex();

        if (!Directory.Exists(objectsDir))
            throw new DirectoryNotFoundException($"objects 目录不存在：{objectsDir}");

        // 只遍历名字是 2 位十六进制的子目录；indexes、log_configs 之类直接跳过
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

    /// <summary>是否为合法的 40 位十六进制 SHA-1。</summary>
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
