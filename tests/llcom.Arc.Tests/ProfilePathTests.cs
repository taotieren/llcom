using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 安装目录只读与用户可写 ProfilePath 分离的单元测试：
/// 覆盖路径解析、可写性探测、用户目录初始化与单实例锁写入失败反馈。
/// </summary>
public sealed class ProfilePathTests
{
    private static string WithSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-profile-{prefix}-{Guid.NewGuid():N}");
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

    private static void ReleaseOwnLock(string lockPath)
    {
        try
        {
            if (!File.Exists(lockPath)) return;
            var pid = Global.TryParseLockPid(File.ReadAllText(lockPath));
            if (!pid.HasValue || pid.Value == Environment.ProcessId)
                File.Delete(lockPath);
        }
        catch { }
    }

    [Fact]
    public void ProfilePathEnvironmentVariable_IsLLCOM_PROFILE_PATH()
    {
        Assert.Equal("LLCOM_PROFILE_PATH", ProfilePathResolver.ProfilePathEnvironmentVariable);
    }

    [Fact]
    public void Resolve_ProfileOverride_WinsOverWritableAppPath()
    {
        var app = NewTempDir("app");
        var overrideDir = NewTempDir("override");
        var userDataRoot = NewTempDir("userdata");
        try
        {
            var result = ProfilePathResolver.Resolve(app, $"  {overrideDir}  ", userDataRoot, true);
            Assert.Equal(WithSeparator(Path.GetFullPath(overrideDir)), result);
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(overrideDir);
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void Resolve_WritableAppPath_UsesPortableMode()
    {
        var app = NewTempDir("app");
        var userDataRoot = NewTempDir("userdata");
        try
        {
            var withNull = ProfilePathResolver.Resolve(app, null, userDataRoot, true, isRunningAsRoot: false);
            var withWhitespace = ProfilePathResolver.Resolve(app, "   ", userDataRoot, true, isRunningAsRoot: false);
            var expected = WithSeparator(Path.GetFullPath(app));
            Assert.Equal(expected, withNull);
            Assert.Equal(expected, withWhitespace);
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void Resolve_ReadOnlyAppPath_FallsBackToUserDataRootLlcom()
    {
        var app = NewTempDir("readonly-app");
        var userDataRoot = NewTempDir("userdata");
        try
        {
            var result = ProfilePathResolver.Resolve(app, null, userDataRoot, false);
            Assert.Equal(WithSeparator(Path.Combine(Path.GetFullPath(userDataRoot), "llcom")), result);

            // 即使 appPath 不可写，显式覆盖仍优先。
            var overrideDir = NewTempDir("override");
            try
            {
                Assert.Equal(
                    WithSeparator(Path.GetFullPath(overrideDir)),
                    ProfilePathResolver.Resolve(app, overrideDir, userDataRoot, false));
            }
            finally
            {
                CleanupDir(overrideDir);
            }
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(userDataRoot);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("override", true)]
    [InlineData("override", false)]
    public void Resolve_AlwaysEndsWithDirectorySeparator(string? mode, bool isAppPathWritable)
    {
        var app = NewTempDir("app");
        var overrideDir = NewTempDir("override");
        var userDataRoot = NewTempDir("userdata");
        try
        {
            var profileOverride = mode is null ? null : overrideDir + Path.DirectorySeparatorChar;
            var result = ProfilePathResolver.Resolve(
                app + Path.DirectorySeparatorChar, profileOverride, userDataRoot, isAppPathWritable);
            Assert.EndsWith(Path.DirectorySeparatorChar.ToString(), result, StringComparison.Ordinal);
            Assert.False(result.EndsWith(new string(Path.DirectorySeparatorChar, 2), StringComparison.Ordinal));
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(overrideDir);
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void Resolve_RelativePaths_AreNormalizedToFullPath()
    {
        var relativeOverride = Path.Combine("llcom-relative", "..", "profile dir ");
        var relativeApp = Path.Combine("llcom-relative", "app dir");
        var userDataRoot = NewTempDir("userdata");
        try
        {
            // 相对 LLCOM_PROFILE_PATH 以用户主目录为基准，不依赖 CWD。
            var overridden = ProfilePathResolver.Resolve(relativeApp, $" {relativeOverride} ", userDataRoot, true);
            Assert.Equal(
                WithSeparator(Path.GetFullPath(Path.Combine(ProfilePathResolver.GetHomeDirectory(), relativeOverride.Trim()))),
                overridden);
            Assert.True(Path.IsPathRooted(overridden));

            // AppPath 自身的相对路径仍按既有 GetFullPath(CWD) 语义归一化。
            var portable = ProfilePathResolver.Resolve(relativeApp, null, userDataRoot, true, isRunningAsRoot: false);
            Assert.Equal(WithSeparator(Path.GetFullPath(relativeApp)), portable);
        }
        finally
        {
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void GetUserDataRoot_MatchesCurrentPlatformConvention()
    {
        var expected = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : OperatingSystem.IsMacOS()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
                : !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"))
                    && Path.IsPathRooted(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!)
                        ? Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!
                        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

        Assert.Equal(WithSeparator(Path.GetFullPath(expected)), WithSeparator(Path.GetFullPath(ProfilePathResolver.GetUserDataRoot())));
    }

    [Fact]
    public void CanWriteToDirectory_ExistingWritableDirectory_ReturnsTrueWithoutLeftovers()
    {
        var dir = NewTempDir("writable");
        try
        {
            Assert.True(ProfilePathResolver.CanWriteToDirectory(dir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        }
        finally
        {
            CleanupDir(dir);
        }
    }

    [Fact]
    public void CanWriteToDirectory_MissingDirectory_ReturnsFalse()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"llcom-profile-missing-{Guid.NewGuid():N}");
        Assert.False(Directory.Exists(missing));
        Assert.False(ProfilePathResolver.CanWriteToDirectory(missing));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void CanWriteToDirectory_ParentIsRegularFile_ReturnsFalse()
    {
        var file = Path.Combine(Path.GetTempPath(), $"llcom-profile-blocker-{Guid.NewGuid():N}");
        File.WriteAllText(file, "not a directory");
        try
        {
            Assert.False(ProfilePathResolver.CanWriteToDirectory(Path.Combine(file, "child")));
            Assert.False(ProfilePathResolver.CanWriteToDirectory(file));
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    [Fact]
    public void EnsureInitialized_FirstRun_CreatesDirectoriesAndCopiesDefaultScripts()
    {
        var app = NewTempDir("app");
        var profile = NewTempDir("profile");
        try
        {
            WriteScript(Path.Combine(app, "core_script", "head.lua"), "-- core v1");
            WriteScript(Path.Combine(app, "user_script_run", "example.lua"), "-- run v1");
            WriteScript(Path.Combine(app, "user_script_send_convert", "default.lua"), "-- send v1");
            WriteScript(Path.Combine(app, "user_script_recv_convert", "default.lua"), "-- recv v1");

            ProfileInitializer.EnsureInitialized(app, profile);

            foreach (var relative in new[]
            {
                "logs",
                "user_script_run",
                Path.Combine("user_script_run", "requires"),
                Path.Combine("user_script_run", "logs"),
                "user_script_send_convert",
                "user_script_recv_convert",
                "core_script",
            })
            {
                Assert.True(Directory.Exists(Path.Combine(profile, relative)), $"missing directory: {relative}");
            }

            Assert.Equal("-- core v1", File.ReadAllText(Path.Combine(profile, "core_script", "head.lua")));
            Assert.Equal("-- run v1", File.ReadAllText(Path.Combine(profile, "user_script_run", "example.lua")));
            Assert.Equal("-- send v1", File.ReadAllText(Path.Combine(profile, "user_script_send_convert", "default.lua")));
            Assert.Equal("-- recv v1", File.ReadAllText(Path.Combine(profile, "user_script_recv_convert", "default.lua")));
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(profile);
        }
    }

    [Fact]
    public void EnsureInitialized_SecondRun_PreservesUserScriptsAndRefreshesCoreScripts()
    {
        var app = NewTempDir("app");
        var profile = NewTempDir("profile");
        try
        {
            WriteScript(Path.Combine(app, "core_script", "head.lua"), "-- core v1");
            WriteScript(Path.Combine(app, "user_script_run", "example.lua"), "-- run v1");
            WriteScript(Path.Combine(app, "user_script_send_convert", "default.lua"), "-- send v1");
            WriteScript(Path.Combine(app, "user_script_recv_convert", "default.lua"), "-- recv v1");
            ProfileInitializer.EnsureInitialized(app, profile);

            var runScript = Path.Combine(profile, "user_script_run", "example.lua");
            var sendScript = Path.Combine(profile, "user_script_send_convert", "default.lua");
            var recvScript = Path.Combine(profile, "user_script_recv_convert", "default.lua");
            var coreScript = Path.Combine(profile, "core_script", "head.lua");

            File.WriteAllText(runScript, "-- user edited run");
            File.WriteAllText(sendScript, "-- user edited send");
            File.WriteAllText(recvScript, "-- user edited recv");
            File.WriteAllText(coreScript, "-- stale core");

            // 模拟升级：安装目录的核心脚本与脚本示例均有更新。
            WriteScript(Path.Combine(app, "core_script", "head.lua"), "-- core v2");
            WriteScript(Path.Combine(app, "user_script_run", "example.lua"), "-- run v2");
            WriteScript(Path.Combine(app, "user_script_send_convert", "default.lua"), "-- send v2");
            WriteScript(Path.Combine(app, "user_script_recv_convert", "default.lua"), "-- recv v2");

            ProfileInitializer.EnsureInitialized(app, profile);

            Assert.Equal("-- user edited run", File.ReadAllText(runScript));
            Assert.Equal("-- user edited send", File.ReadAllText(sendScript));
            Assert.Equal("-- user edited recv", File.ReadAllText(recvScript));
            Assert.Equal("-- core v2", File.ReadAllText(coreScript));

            // 用户新建的脚本也不应被清理。
            var customScript = Path.Combine(profile, "user_script_run", "custom.lua");
            File.WriteAllText(customScript, "-- custom");
            ProfileInitializer.EnsureInitialized(app, profile);
            Assert.Equal("-- custom", File.ReadAllText(customScript));
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(profile);
        }
    }

    [Fact]
    public void EnsureInitialized_SamePath_DoesNotTouchExistingFiles()
    {
        var profile = NewTempDir("same-path");
        var fixedTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            var scripts = new[]
            {
                Path.Combine(profile, "core_script", "head.lua"),
                Path.Combine(profile, "user_script_run", "example.lua"),
                Path.Combine(profile, "user_script_send_convert", "default.lua"),
                Path.Combine(profile, "user_script_recv_convert", "default.lua"),
            };
            foreach (var script in scripts)
            {
                WriteScript(script, $"-- untouched {Path.GetFileName(script)}");
                File.SetLastWriteTimeUtc(script, fixedTime);
            }

            ProfileInitializer.EnsureInitialized(profile, profile);

            foreach (var script in scripts)
            {
                Assert.Equal($"-- untouched {Path.GetFileName(script)}", File.ReadAllText(script));
                Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(script));
            }
        }
        finally
        {
            CleanupDir(profile);
        }
    }

    [Fact]
    public void EnsureInitialized_MissingAppPath_DoesNotThrow()
    {
        var app = Path.Combine(Path.GetTempPath(), $"llcom-profile-noapp-{Guid.NewGuid():N}");
        var profile = NewTempDir("profile");
        try
        {
            ProfileInitializer.EnsureInitialized(app, profile);
            Assert.True(Directory.Exists(profile));
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(profile);
        }
    }

    [Fact]
    public void TryAcquireLockAt_WritableDirectory_AcquiresLock()
    {
        var dir = NewTempDir("lock");
        var lockPath = Path.Combine(dir, "lock");
        try
        {
            Assert.True(Global.TryAcquireLockAt(lockPath, out var error));
            Assert.True(string.IsNullOrWhiteSpace(error));
            Assert.True(File.Exists(lockPath));
        }
        finally
        {
            ReleaseOwnLock(lockPath);
            CleanupDir(dir);
        }
    }

    [Fact]
    public void TryAcquireLockAt_StaleLockDeleteFailure_ReturnsFalseWithActionableError()
    {
        if ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && ProfilePathResolver.IsRunningAsRoot())
            return; // root 忽略 Unix 目录写权限位，无法用只读目录构造删除失败
        var dir = NewTempDir("stale-lock");
        var lockPath = Path.Combine(dir, "lock");
        File.WriteAllText(lockPath, "999999"); // 不存在的 PID，判定为陈旧 lock
        FileStream? windowsHolder = null;
        UnixFileMode? originalMode = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Windows：持有只读句柄（FileShare.Read），允许读取 PID 但阻止删除。
                windowsHolder = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                // Unix：目录只读后非 root 用户无法删除其中的 lock 文件。
                originalMode = File.GetUnixFileMode(dir);
                File.SetUnixFileMode(dir, originalMode.Value
                    & ~UnixFileMode.UserWrite & ~UnixFileMode.GroupWrite & ~UnixFileMode.OtherWrite);
            }

            Assert.False(Global.TryAcquireLockAt(lockPath, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Contains(lockPath, error!, StringComparison.Ordinal);
            Assert.Contains(ProfilePathResolver.ProfilePathEnvironmentVariable, error!, StringComparison.Ordinal);
        }
        finally
        {
            windowsHolder?.Dispose();
            if (originalMode.HasValue && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
                File.SetUnixFileMode(dir, originalMode.Value);
            ReleaseOwnLock(lockPath);
            CleanupDir(dir);
        }
    }

    [Fact]
    public void TryAcquireLockAt_UnwritableParent_ReturnsFalseWithError()
    {
        var blocker = Path.Combine(Path.GetTempPath(), $"llcom-profile-lock-blocker-{Guid.NewGuid():N}");
        File.WriteAllText(blocker, "not a directory");
        try
        {
            var lockPath = Path.Combine(blocker, "lock");
            Assert.False(Global.TryAcquireLockAt(lockPath, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally
        {
            try { File.Delete(blocker); } catch { }
        }
    }
}
