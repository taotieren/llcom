using System.Reflection;
using System.Runtime.InteropServices;
using Llcom.Arc.Tools;

namespace Llcom.Arc;

public static class PlatformInfo
{
    public static string Current =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "Linux" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macOS" :
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows" :
        "Unknown";

    public static string Architecture => RuntimeInformation.ProcessArchitecture.ToString();

    public static string RuntimeDescription =>
        $"{RuntimeInformation.FrameworkDescription} / {Architecture} / {Current}";

    /// <summary>程序集信息版本；SDK 默认在 + 后附带 git SHA。</summary>
    public static string InformationalVersion =>
        typeof(PlatformInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    /// <summary>操作系统版本描述，用于排查运行时与系统兼容性。</summary>
    public static string OsDescription => RuntimeInformation.OSDescription;

    /// <summary>.NET 运行时标识符（RID）。</summary>
    public static string RuntimeIdentifier => RuntimeInformation.RuntimeIdentifier;

    /// <summary>与 Global.AppPath 一致的应用目录，不触发 Global 静态初始化。</summary>
    public static string AppPath => ResolvePaths().AppPath;

    /// <summary>与 Global.ProfilePath 一致的用户配置目录，不触发 Global 静态初始化、不写用户配置。</summary>
    public static string ProfilePath => ResolvePaths().ProfilePath;

    public static bool IsAppPathWritable => ResolvePaths().AppWritable;

    public static bool IsProfilePathWritable => ResolvePaths().ProfileWritable;

    /// <summary>DOTNET_BUNDLE_EXTRACT_BASE_DIR 环境变量；未设置时为 .NET 默认解压目录（$HOME/.net）。</summary>
    public static string BundleExtractDirectory =>
        Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR")
        ?? DefaultBundleExtractDirectory();

    public static bool HasBundleExtractDirectoryOverride =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR"));

    /// <summary>--check 附加诊断信息；不改动 RuntimeDescription 的既有格式语义。</summary>
    public static string CheckDiagnostics()
    {
        var paths = ResolvePaths();
        var extractSource = HasBundleExtractDirectoryOverride ? "env" : "default $HOME/.net";
        return string.Join(Environment.NewLine, new[]
        {
            $"AssemblyInformationalVersion: {InformationalVersion}",
            $"OS: {OsDescription}",
            $"RID: {RuntimeIdentifier}",
            $"AppPath: {paths.AppPath} (writable: {paths.AppWritable})",
            $"ProfilePath: {paths.ProfilePath} (writable: {paths.ProfileWritable})",
            $"DOTNET_BUNDLE_EXTRACT_BASE_DIR: {BundleExtractDirectory} ({extractSource})",
        });
    }

    private static (string AppPath, string ProfilePath, bool AppWritable, bool ProfileWritable) ResolvePaths()
    {
        var app = (AppContext.BaseDirectory ?? Directory.GetCurrentDirectory())
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var appWritable = ProfilePathResolver.CanWriteToDirectory(app);
        var profile = ProfilePathResolver.Resolve(
            app,
            Environment.GetEnvironmentVariable(ProfilePathResolver.ProfilePathEnvironmentVariable),
            ProfilePathResolver.GetUserDataRoot(),
            appWritable);
        var profileWritable = ProfilePathResolver.CanWriteToDirectory(profile);
        return (app, profile, appWritable, profileWritable);
    }

    private static string DefaultBundleExtractDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable("HOME")
                ?? Environment.GetEnvironmentVariable("USERPROFILE")
                ?? ".";

        return OperatingSystem.IsWindows()
            ? Path.Combine(home, "AppData", "Local", "Temp", ".net")
            : Path.Combine(home, ".net");
    }
}
