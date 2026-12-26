namespace Llcom.Arc.Services;

/// <summary>
/// 首次启动准备用户配置目录与默认脚本，语义对齐旧版 llcom/Tools/Global.cs:201-327 的 Initial()。
/// 核心脚本每次启动覆盖，用户脚本仅缺失时复制；全程 best-effort，不阻断启动。
/// </summary>
public static class ProfileInitializer
{
    private const int MaxLinkHops = 64;
    private const int MaxPathSteps = 1024;

    /// <summary>
    /// contentRoot 为只读默认脚本来源；缺省时回退到 appPath，保持便携目录与既有单元测试语义。
    /// </summary>
    public static void EnsureInitialized(string appPath, string profilePath, string? contentRoot = null)
    {
        if (string.IsNullOrWhiteSpace(appPath) || string.IsNullOrWhiteSpace(profilePath)) return;
        var app = Normalize(appPath);
        var profile = Normalize(profilePath);
        if (SamePath(app, profile)) return;
        var resources = Normalize(string.IsNullOrWhiteSpace(contentRoot) ? appPath : contentRoot);

        var directories = new[]
        {
            profile,
            Path.Combine(profile, "logs"),
            Path.Combine(profile, "user_script_run"),
            Path.Combine(profile, "user_script_run", "requires"),
            Path.Combine(profile, "user_script_run", "logs"),
            Path.Combine(profile, "user_script_send_convert"),
            Path.Combine(profile, "user_script_recv_convert"),
            Path.Combine(profile, "core_script"),
        };
        foreach (var directory in directories)
        {
            try { Directory.CreateDirectory(directory); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        CopyScripts(Path.Combine(resources, "core_script"), Path.Combine(profile, "core_script"), "*", overwrite: true);
        foreach (var kind in new[] { "user_script_run", "user_script_send_convert", "user_script_recv_convert" })
            CopyScripts(Path.Combine(resources, kind), Path.Combine(profile, kind), "*.lua", overwrite: false);
    }

    private static void CopyScripts(string sourceDir, string targetDir, string searchPattern, bool overwrite)
    {
        if (SamePath(sourceDir, targetDir)) return;
        try
        {
            if (!Directory.Exists(sourceDir)) return;
            foreach (var source in Directory.EnumerateFiles(sourceDir, searchPattern, SearchOption.TopDirectoryOnly))
            {
                var target = Path.Combine(targetDir, Path.GetFileName(source));
                if (SamePath(source, target)) continue;
                try
                {
                    if (!overwrite && File.Exists(target)) continue;
                    File.Copy(source, target, overwrite);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool SamePath(string left, string right)
    {
        var a = ResolveSymbolicLinks(left);
        var b = ResolveSymbolicLinks(right);
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;

        // Windows 与常见 APFS/HFS+ 大小写不敏感，但 macOS APFS 卷也可大小写敏感。
        // 仅大小写不同时，用实际目录项确认二者是否指向同一条目，避免 File.Copy 自覆盖。
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return false;
            return string.Equals(CanonicalizeCaseAliases(a), CanonicalizeCaseAliases(b), StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>逐级解析路径中的符号链接（含中间目录与文件），带跳数上限防止链接环。</summary>
    private static string ResolveSymbolicLinks(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var pending = new Stack<string>();
        var initial = SplitSegments(full[root.Length..]);
        for (var i = initial.Length - 1; i >= 0; i--) pending.Push(initial[i]);

        var current = root;
        var steps = 0;
        var linkHops = 0;
        while (pending.Count > 0 && steps++ < MaxPathSteps && linkHops < MaxLinkHops)
        {
            var segment = pending.Pop();
            if (segment == ".") continue;
            if (segment == "..")
            {
                current = Path.GetFullPath(Path.Combine(current, ".."));
                continue;
            }

            current = Path.GetFullPath(Path.Combine(current, segment));
            var linkTarget = TryGetLinkTarget(current);
            if (linkTarget is null) continue;

            linkHops++;
            var target = Path.IsPathRooted(linkTarget)
                ? Path.GetFullPath(linkTarget)
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(current) ?? root, linkTarget));
            var targetRoot = Path.GetPathRoot(target) ?? root;
            current = targetRoot;
            var targetSegments = SplitSegments(target[targetRoot.Length..]);
            for (var i = targetSegments.Length - 1; i >= 0; i--) pending.Push(targetSegments[i]);
        }
        return Normalize(current);
    }

    private static string? TryGetLinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget;
        }
        catch { return null; }
    }

    /// <summary>用磁盘上实际目录项的大小写名称规范化路径，区分大小写敏感与不敏感卷。</summary>
    private static string CanonicalizeCaseAliases(string path)
    {
        var root = Path.GetPathRoot(path) ?? string.Empty;
        var segments = SplitSegments(path[root.Length..]);
        var current = root;
        foreach (var segment in segments)
        {
            var candidate = Path.Combine(current, segment);
            if (Directory.Exists(candidate) || File.Exists(candidate))
                current = Path.Combine(current, FindActualEntryName(current, segment));
            else
                current = candidate;
        }
        return Normalize(current);
    }

    private static string FindActualEntryName(string parent, string segment)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent))
            {
                var name = Path.GetFileName(entry.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(name, segment, StringComparison.Ordinal)) return segment;
            }
            // 路径存在却没有精确大小写匹配：所在卷大小写不敏感，取磁盘上的真实名称。
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent))
            {
                var name = Path.GetFileName(entry.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(name, segment, StringComparison.OrdinalIgnoreCase)) return name;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return segment;
    }

    private static string[] SplitSegments(string path) => path.Split(
        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
}
