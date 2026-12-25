using System.Text;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 日志文件枚举与尾部读取。兼容旧版 logs/logYYYYMMDD.txt、user_script_run/logs/logYYYYMMDD.txt
/// 与现有 logs/uart.log / logs/lua.log；按文件时间排序并限制单文件大小，阻断路径穿越。
/// </summary>
public static class LogReader
{
    /// <summary>单文件最大读取字节数，防止超大日志拖垮界面。</summary>
    public const long MaxReadFileBytes = 8L * 1024 * 1024;

    /// <summary>单次最多合并的日志文件数（对齐旧版 30 天保留上限）。</summary>
    private const int MaxFiles = 30;

    public static IReadOnlyList<string> ReadTail(string path, int count, string? query = null)
    {
        if (!File.Exists(path)) return new[] { "(empty)" };
        var lines = ReadMatchingTail(path, count, query);
        return lines.Length == 0 ? new[] { "(no matches)" } : lines;
    }

    /// <summary>按文件时间升序合并多个已校验日志文件的尾部匹配行。</summary>
    public static IReadOnlyList<string> ReadTail(IEnumerable<string> paths, int count, string? query = null)
    {
        var files = paths
            .Select(SafeFullPath)
            .Where(p => p is not null && File.Exists(p))
            .Select(p => new FileInfo(p!))
            .OrderBy(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.FullName, StringComparer.Ordinal)
            .Take(MaxFiles)
            .ToArray();

        if (files.Length == 0) return new[] { "(empty)" };

        var collected = new List<string>();
        foreach (var file in files)
            collected.AddRange(ReadMatchingTail(file.FullName, count, query));

        if (collected.Count > count)
            collected.RemoveRange(0, collected.Count - count);

        return collected.Count == 0 ? new[] { "(no matches)" } : collected;
    }

    /// <summary>
    /// 列出指定类别的日志文件（按最近修改时间降序）。只枚举 profilePath 下固定目录与文件名模式，
    /// 阻断路径穿越。kind 接受 "uart.log"/"uart" 或 "lua.log"/"lua"。
    /// </summary>
    public static IReadOnlyList<string> ListLogFiles(string profilePath, string kind)
    {
        var root = SafeFullPath(profilePath);
        if (root is null) return Array.Empty<string>();

        var isLua = kind.Equals("lua.log", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("lua", StringComparison.OrdinalIgnoreCase);

        var logDir = Path.Combine(root, Logger.LogDirectoryName);
        var luaDir = Path.Combine(root, Logger.LuaLogDirectoryName);
        var candidates = new List<string>();

        if (isLua)
        {
            AddMatching(candidates, luaDir, "log*.txt");
            AddMatching(candidates, logDir, "lua.log");
        }
        else
        {
            AddMatching(candidates, logDir, "log*.txt");
            AddMatching(candidates, logDir, "uart.log");
        }

        return candidates
            .Distinct(StringComparer.Ordinal)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Take(MaxFiles)
            .Select(f => f.FullName)
            .ToArray();
    }

    private static void AddMatching(List<string> result, string directory, string pattern)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var root = SafeFullPath(directory);
            if (root is null) return;
            foreach (var path in Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly))
            {
                var safe = SafeFullPath(path);
                if (safe is not null && IsWithin(safe, root)) result.Add(safe);
            }
        }
        catch { }
    }

    private static string[] ReadMatchingTail(string path, int count, string? query)
    {
        if (count <= 0) return Array.Empty<string>();
        // 与 Logger.Append/RotateIfNeeded 共用同一把锁，避免 Windows 上读取与轮转竞争。
        lock (Logger.GetLogSyncRoot(Path.GetFileName(path)))
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) return Array.Empty<string>();

                string[] lines;
                // FileShare.ReadWrite 与 Logger.Append 的写入共享模式一致，Windows 上不会被占用检测打断。
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (info.Length <= MaxReadFileBytes)
                    {
                        using var reader = new StreamReader(stream, Encoding.UTF8);
                        var collected = new List<string>();
                        while (reader.ReadLine() is { } line) collected.Add(line);
                        lines = collected.ToArray();
                    }
                    else
                    {
                        // 只读取末尾 MaxReadFileBytes 字节，避免一次性加载超大文件。
                        stream.Seek(-MaxReadFileBytes, SeekOrigin.End);
                        var buffer = new byte[MaxReadFileBytes];
                        var read = stream.Read(buffer, 0, buffer.Length);
                        var text = Encoding.UTF8.GetString(buffer, 0, read);
                        var split = text.Split('\n');
                        lines = split.Skip(1).Select(l => l.TrimEnd('\r')).ToArray(); // 首行可能被截断
                    }
                }

                return lines
                    .Where(line => string.IsNullOrWhiteSpace(query) || line.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .Reverse()
                    .Take(count)
                    .Reverse()
                    .ToArray();
            }
            catch { return Array.Empty<string>(); }
        }
    }

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/', '\\');
        if (segments.Any(s => s == "..")) return null;
        try
        {
            var full = Path.GetFullPath(path);
            return full.Contains('\0') ? null : full;
        }
        catch { return null; }
    }

    private static bool IsWithin(string fullPath, string baseDirectory)
    {
        var root = SafeFullPath(baseDirectory);
        if (root is null) return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, comparison);
    }
}
