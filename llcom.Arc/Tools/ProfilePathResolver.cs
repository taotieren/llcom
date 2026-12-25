using System.Runtime.InteropServices;

namespace Llcom.Arc.Tools;

/// <summary>
/// 解析用户可写配置目录：便携包保留运行目录语义，只读安装目录、系统安装前缀或 root 运行回退到用户数据目录。
/// </summary>
public static class ProfilePathResolver
{
    public const string ProfilePathEnvironmentVariable = "LLCOM_PROFILE_PATH";

    private static readonly string[] SystemInstallPrefixes = { "/usr", "/opt", "/Applications" };

    public static string Resolve(string appPath, string? profileOverride, string userDataRoot, bool isAppPathWritable)
        => Resolve(appPath, profileOverride, userDataRoot, isAppPathWritable, IsRunningAsRoot());

    /// <summary>
    /// 解析用户配置目录；isRunningAsRoot 供测试注入，生产调用由进程真实 euid 决定。
    /// </summary>
    public static string Resolve(
        string appPath,
        string? profileOverride,
        string userDataRoot,
        bool isAppPathWritable,
        bool isRunningAsRoot)
    {
        var trimmedOverride = profileOverride?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedOverride))
            return ResolveOverride(trimmedOverride);

        var app = Path.GetFullPath(appPath);
        // Unix 下 root（euid==0）或位于系统安装前缀时，即使目录可写也不允许把用户数据写进系统包目录。
        if (isAppPathWritable && !IsSystemInstallPath(app) && !(IsUnix() && isRunningAsRoot))
            return WithTrailingSeparator(app);

        return WithTrailingSeparator(Path.Combine(userDataRoot, "llcom"));
    }

    public static bool CanWriteToDirectory(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return false;
            // 系统安装前缀不做写探针：root 下创建/删除探测文件会短暂修改系统包或已签名 .app bundle 内容。
            if (IsSystemInstallPath(path)) return false;
            var probe = Path.Combine(path, $".llcom-write-{Guid.NewGuid():N}");
            try
            {
                using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return true;
            }
            finally
            {
                if (File.Exists(probe)) File.Delete(probe);
            }
        }
        catch { return false; }
    }

    /// <summary>Unix 下判断有效用户是否为 root（geteuid()==0）。</summary>
    public static bool IsRunningAsRoot()
    {
        if (!IsUnix()) return false;
        try { return GetEffectiveUserId() == 0; }
        catch { return false; }
    }

    /// <summary>判断路径是否位于 Unix 系统安装前缀（/usr、/opt、/Applications）。</summary>
    public static bool IsSystemInstallPath(string path)
    {
        if (!IsUnix() || string.IsNullOrWhiteSpace(path)) return false;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch { return false; }

        foreach (var prefix in SystemInstallPrefixes)
        {
            if (string.Equals(normalized, prefix, StringComparison.Ordinal)
                || normalized.StartsWith(prefix + "/", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static string GetHomeDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable("HOME")
                ?? Environment.GetEnvironmentVariable("USERPROFILE")
                ?? ".";

        return Path.GetFullPath(home);
    }

    public static string GetUserDataRoot()
    {
        var home = GetHomeDirectory();

        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(local)
                ? Path.Combine(home, "AppData", "Local")
                : local;
        }

        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support");

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return !string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg)
            ? xdg
            : Path.Combine(home, ".config");
    }

    /// <summary>
    /// 绝对路径覆盖保持原样；相对路径固定以用户主目录为基准，避免 CWD（Finder/桌面启动器常为 /）影响。
    /// </summary>
    private static string ResolveOverride(string trimmedOverride)
    {
        if (OperatingSystem.IsWindows() && trimmedOverride.Length >= 2 && trimmedOverride[1] == ':'
            && !Path.IsPathFullyQualified(trimmedOverride))
        {
            throw new ArgumentException(
                $"环境变量 {ProfilePathEnvironmentVariable} 不支持依赖当前目录的盘符相对路径（{trimmedOverride}）；请改用完整绝对路径。",
                ProfilePathEnvironmentVariable);
        }

        if (Path.IsPathFullyQualified(trimmedOverride))
            return WithTrailingSeparator(Path.GetFullPath(trimmedOverride));

        var home = GetHomeDirectory();
        var resolved = Path.GetFullPath(Path.Combine(home, trimmedOverride));
        var homePrefix = WithTrailingSeparator(home);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!resolved.StartsWith(homePrefix, comparison))
        {
            throw new ArgumentException(
                $"环境变量 {ProfilePathEnvironmentVariable} 的相对路径不得越出用户主目录（{home}）：{trimmedOverride}；请改用绝对路径。",
                ProfilePathEnvironmentVariable);
        }
        return WithTrailingSeparator(resolved);
    }

    private static bool IsUnix() => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private static string WithTrailingSeparator(string path)
    {
        var sep = Path.DirectorySeparatorChar;
        return path.TrimEnd(sep, Path.AltDirectorySeparatorChar) + sep;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
