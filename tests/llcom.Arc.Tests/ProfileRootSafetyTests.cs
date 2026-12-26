using System.Globalization;
using System.Runtime.InteropServices;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// root 运行保护、LLCOM_PROFILE_PATH 相对路径基准、符号链接与大小写别名路径判定回归测试。
/// </summary>
public sealed class ProfileRootSafetyTests
{
    private static bool IsUnix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private static string WithSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-root-safety-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    private static void WriteScript(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Resolve_UnixRoot_UsesUserDataRootEvenWhenAppPathIsWritable()
    {
        var app = NewTempDir("root-app");
        var userDataRoot = NewTempDir("root-userdata");
        try
        {
            var expected = WithSeparator(Path.Combine(userDataRoot, "llcom"));
            Assert.Equal(expected, ProfilePathResolver.Resolve(app, null, userDataRoot, true, isRunningAsRoot: true));
            // 非 root 下同一可写便携目录仍保持既有便携语义。
            Assert.Equal(WithSeparator(app), ProfilePathResolver.Resolve(app, null, userDataRoot, true, isRunningAsRoot: false));
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(userDataRoot);
        }
    }

    [Theory]
    [InlineData("/usr", true)]
    [InlineData("/usr/lib/llcom", true)]
    [InlineData("/opt", true)]
    [InlineData("/opt/llcom", true)]
    [InlineData("/Applications", true)]
    [InlineData("/Applications/llcom.app", true)]
    [InlineData("/usrlocal/llcom", false)]
    [InlineData("/opt-out/llcom", false)]
    [InlineData("/Applications2/llcom.app", false)]
    public void IsSystemInstallPath_MatchesExactPrefixesOnly(string path, bool expectedOnUnix)
    {
        Assert.Equal(IsUnix && expectedOnUnix, ProfilePathResolver.IsSystemInstallPath(path));
    }

    [Theory]
    [InlineData("/usr/lib/llcom")]
    [InlineData("/opt/llcom")]
    [InlineData("/Applications/llcom.app")]
    public void Resolve_UnixSystemInstallPrefix_FallsBackEvenWhenWritable(string systemAppPath)
    {
        if (!IsUnix) return;
        var userDataRoot = NewTempDir("system-userdata");
        try
        {
            var expected = WithSeparator(Path.Combine(userDataRoot, "llcom"));
            Assert.Equal(expected, ProfilePathResolver.Resolve(
                systemAppPath, null, userDataRoot, isAppPathWritable: true, isRunningAsRoot: false));
        }
        finally
        {
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void Resolve_ExplicitAbsoluteOverride_WinsOverRootAndSystemPrefix()
    {
        var overrideDir = NewTempDir("explicit-override");
        var userDataRoot = NewTempDir("override-userdata");
        try
        {
            var expected = WithSeparator(overrideDir);
            Assert.Equal(expected, ProfilePathResolver.Resolve(
                "/usr/lib/llcom", overrideDir, userDataRoot, isAppPathWritable: true, isRunningAsRoot: true));
        }
        finally
        {
            CleanupDir(overrideDir);
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void Resolve_RelativeOverride_IsAnchoredToHomeDirectory()
    {
        var relative = Path.Combine("llcom-root-safety", "profile dir");
        var expected = WithSeparator(Path.GetFullPath(Path.Combine(ProfilePathResolver.GetHomeDirectory(), relative)));
        var result = ProfilePathResolver.Resolve("/usr/lib/llcom", relative, "/unused", true, isRunningAsRoot: true);
        Assert.Equal(expected, result);
        Assert.True(Path.IsPathRooted(result));
        // 不应退化成 CWD 相对路径（除非当前目录恰好就是主目录）。
        if (!string.Equals(Path.GetFullPath(relative), expected, StringComparison.Ordinal))
            Assert.NotEqual(WithSeparator(Path.GetFullPath(relative)), result);
    }

    [Fact]
    public void Resolve_RelativeOverride_EscapingHome_ThrowsActionableError()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            ProfilePathResolver.Resolve("/tmp/llcom", "../llcom-outside-home", "/unused", true));
        Assert.Contains(ProfilePathResolver.ProfilePathEnvironmentVariable, ex.Message, StringComparison.Ordinal);
        Assert.Contains(ProfilePathResolver.GetHomeDirectory(), ex.Message, StringComparison.Ordinal);
        Assert.Contains("绝对路径", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IsRunningAsRoot_MatchesEffectiveUserId()
    {
        if (!IsUnix)
        {
            Assert.False(ProfilePathResolver.IsRunningAsRoot());
            return;
        }
        Assert.Equal(GetEffectiveUserId() == 0, ProfilePathResolver.IsRunningAsRoot());
    }

    [Fact]
    public void CanWriteToDirectory_SystemInstallPrefix_DoesNotCreateProbeFile()
    {
        if (!IsUnix) return;
        var candidates = new[] { "/usr", "/opt", "/Applications" };
        var checkedAny = false;
        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            checkedAny = true;
            var before = Directory.EnumerateFileSystemEntries(dir)
                .Where(e => Path.GetFileName(e).StartsWith(".llcom-write-", StringComparison.Ordinal))
                .OrderBy(e => e, StringComparer.Ordinal)
                .ToArray();
            Assert.False(ProfilePathResolver.CanWriteToDirectory(dir), $"expected no write probe in {dir}");
            var after = Directory.EnumerateFileSystemEntries(dir)
                .Where(e => Path.GetFileName(e).StartsWith(".llcom-write-", StringComparison.Ordinal))
                .OrderBy(e => e, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(before, after);
        }
        Assert.True(checkedAny, "no system install prefix directory available on this host");
    }

    [Fact]
    public void EnsureInitialized_SymlinkedProfileToApp_DoesNotSelfOverwrite()
    {
        if (!IsUnix) return;
        var baseDir = NewTempDir("symlink-profile");
        var app = Path.Combine(baseDir, "App");
        var link = Path.Combine(baseDir, "ProfileLink");
        var fixedTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            var core = Path.Combine(app, "core_script", "head.lua");
            var user = Path.Combine(app, "user_script_run", "example.lua");
            WriteScript(core, "-- core v2");
            WriteScript(user, "-- run v2");
            File.SetLastWriteTimeUtc(core, fixedTime);
            File.SetLastWriteTimeUtc(user, fixedTime);
            Directory.CreateSymbolicLink(link, app);
            var entriesBefore = Directory.EnumerateFileSystemEntries(app).OrderBy(e => e, StringComparer.Ordinal).ToArray();

            ProfileInitializer.EnsureInitialized(app, link + Path.DirectorySeparatorChar);

            Assert.Equal("-- core v2", File.ReadAllText(core));
            Assert.Equal("-- run v2", File.ReadAllText(user));
            Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(core));
            Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(user));
            Assert.Equal(entriesBefore, Directory.EnumerateFileSystemEntries(app).OrderBy(e => e, StringComparer.Ordinal).ToArray());
        }
        finally
        {
            CleanupDir(baseDir);
        }
    }

    [Fact]
    public void EnsureInitialized_SymlinkedAncestor_RecognizedAsSamePath()
    {
        if (!IsUnix) return;
        var baseDir = NewTempDir("symlink-ancestor");
        var real = Path.Combine(baseDir, "Real");
        var app = Path.Combine(real, "App");
        var alias = Path.Combine(baseDir, "Alias");
        var fixedTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            var core = Path.Combine(app, "core_script", "head.lua");
            WriteScript(core, "-- core v2");
            File.SetLastWriteTimeUtc(core, fixedTime);
            Directory.CreateSymbolicLink(alias, real);
            var profileThroughAlias = Path.Combine(alias, "App");

            ProfileInitializer.EnsureInitialized(app, profileThroughAlias);

            Assert.Equal("-- core v2", File.ReadAllText(core));
            Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(core));
            Assert.False(Directory.Exists(Path.Combine(app, "logs")), "same directory via symlinked ancestor must be skipped");
        }
        finally
        {
            CleanupDir(baseDir);
        }
    }

    [Fact]
    public void EnsureInitialized_CaseOnlyDifferentDirectories_RespectsVolumeCaseSensitivity()
    {
        var baseDir = NewTempDir("case-alias");
        var app = Path.Combine(baseDir, "AppDir");
        var profile = Path.Combine(baseDir, "appdir");
        var fixedTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            Directory.CreateDirectory(app);
            var caseSensitiveVolume = !Directory.Exists(profile);
            if (caseSensitiveVolume) Directory.CreateDirectory(profile);

            var core = Path.Combine(app, "core_script", "head.lua");
            var user = Path.Combine(app, "user_script_run", "example.lua");
            WriteScript(core, "-- core v2");
            WriteScript(user, "-- run v2");
            File.SetLastWriteTimeUtc(core, fixedTime);
            File.SetLastWriteTimeUtc(user, fixedTime);

            ProfileInitializer.EnsureInitialized(app, profile);

            if (caseSensitiveVolume)
            {
                // 大小写敏感卷（如 APFS Case-sensitive）上两个目录不同，必须初始化默认脚本。
                Assert.Equal("-- core v2", File.ReadAllText(Path.Combine(profile, "core_script", "head.lua")));
                Assert.Equal("-- run v2", File.ReadAllText(Path.Combine(profile, "user_script_run", "example.lua")));
            }
            else
            {
                // 大小写不敏感卷上是同一个目录，不得自覆盖。
                Assert.Equal("-- core v2", File.ReadAllText(core));
                Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(core));
                Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(user));
            }
        }
        finally
        {
            CleanupDir(baseDir);
        }
    }

    private static void AssertLockFailureIsActionable(string lockPath)
    {
        Assert.False(Global.TryAcquireLockAt(lockPath, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Contains(lockPath, error!, StringComparison.Ordinal);
        Assert.Contains(ProfilePathResolver.ProfilePathEnvironmentVariable, error!, StringComparison.Ordinal);
    }

    /// <summary>
    /// 陈旧 lock 删除失败的可操作报错回归：Unix root 忽略目录写权限（CAP_DAC_OVERRIDE），
    /// 不能再用去掉目录写位制造删除失败，否则以 root 运行测试时会产生误报。
    /// </summary>
    [Fact]
    public void TryAcquireLockAt_StaleLockDeleteFailure_IsRootSafe()
    {
        var dir = NewTempDir("stale-lock-root-safe");
        var lockPath = Path.Combine(dir, "lock");
        File.WriteAllText(lockPath, "999999"); // 不存在的 PID，判定为陈旧 lock
        FileStream? windowsHolder = null;
        UnixFileMode? originalMode = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Windows：持有只读句柄（FileShare.Read）允许读取 PID 但阻止删除，与管理员权限无关。
                windowsHolder = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                AssertLockFailureIsActionable(lockPath);
            }
            else if (ProfilePathResolver.IsRunningAsRoot())
            {
                // Unix root 会绕过目录写位，删除陈旧 lock 成功并写入当前 PID；断言该真实语义避免误报。
                Assert.True(Global.TryAcquireLockAt(lockPath, out var rootError));
                Assert.True(string.IsNullOrWhiteSpace(rootError));
                Assert.Equal(Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    File.ReadAllText(lockPath).Trim());
                // 与权限无关的可操作错误路径在 root 下仍须保留覆盖。
                var occupiedDir = Path.Combine(dir, "occupied-lock");
                Directory.CreateDirectory(occupiedDir);
                Assert.False(Global.TryAcquireLockAt(occupiedDir, out var occupiedError));
                Assert.False(string.IsNullOrWhiteSpace(occupiedError));
                Assert.Contains(occupiedDir, occupiedError!, StringComparison.Ordinal);
            }
            else if (IsUnix)
            {
                // Unix 非 root：目录去掉写位后 File.Delete 失败。
                originalMode = File.GetUnixFileMode(dir);
                File.SetUnixFileMode(dir, originalMode.Value
                    & ~UnixFileMode.UserWrite & ~UnixFileMode.GroupWrite & ~UnixFileMode.OtherWrite);
                AssertLockFailureIsActionable(lockPath);
            }
        }
        finally
        {
            windowsHolder?.Dispose();
            if (originalMode.HasValue && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
                File.SetUnixFileMode(dir, originalMode.Value);
            try
            {
                if (File.Exists(lockPath))
                {
                    var pid = Global.TryParseLockPid(File.ReadAllText(lockPath));
                    if (!pid.HasValue || pid.Value == Environment.ProcessId)
                        File.Delete(lockPath);
                }
            }
            catch { }
            CleanupDir(dir);
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
