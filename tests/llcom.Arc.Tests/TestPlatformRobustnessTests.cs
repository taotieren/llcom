using System.Reflection;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 测试平台鲁棒性回归：LLCOM_PROFILE_PATH 相对路径基准、root/系统安装前缀回退、
/// ProfileInitializer.SamePath 的大小写别名与符号链接判定，以及 workflow 文本换行的检出无关性。
/// 全部基于纯函数或受控临时目录，不依赖真实 root，也不查找源码仓库根目录。
/// </summary>
public sealed class TestPlatformRobustnessTests
{
    private static bool IsUnix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private static string WithSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-platform-robust-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    /// <summary>workflow 文本断言前统一换行，兼容 CRLF/LF 两种 git 检出。</summary>
    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static MethodInfo GetSamePathMethod()
    {
        var method = typeof(ProfileInitializer).GetMethod(
            "SamePath", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return method!;
    }

    private static bool InvokeSamePath(MethodInfo method, string left, string right)
        => (bool)method.Invoke(null, new object[] { left, right })!;

    [Theory]
    [InlineData("llcom-profile")]
    [InlineData("llcom-profile/nested")]
    [InlineData(" llcom-profile/with space ")]
    public void Resolve_RelativeProfileOverride_IsAnchoredToHomeNotCurrentDirectory(string relative)
    {
        var trimmed = relative.Trim();
        var home = ProfilePathResolver.GetHomeDirectory();
        var expected = WithSeparator(Path.GetFullPath(Path.Combine(home, trimmed)));
        var result = ProfilePathResolver.Resolve(
            "/usr/lib/llcom", relative, "/unused", isAppPathWritable: true, isRunningAsRoot: true);

        Assert.Equal(expected, result);
        Assert.True(Path.IsPathRooted(result));
        // 不应退化为以 CWD 为基准的相对路径（除非 CWD 恰好就是主目录）。
        var cwdBased = WithSeparator(Path.GetFullPath(trimmed));
        if (!string.Equals(cwdBased, expected, StringComparison.Ordinal))
            Assert.NotEqual(cwdBased, result);
    }

    [Fact]
    public void Resolve_RelativeProfileOverride_EscapingHome_IsRejected()
    {
        var candidates = new[]
        {
            Path.Combine("..", "llcom-outside-home"),
            Path.Combine("sub", "..", "..", "llcom-outside-home"),
        };
        foreach (var relative in candidates)
        {
            var ex = Assert.Throws<ArgumentException>(() => ProfilePathResolver.Resolve(
                "/tmp/llcom", relative, "/unused", isAppPathWritable: true, isRunningAsRoot: false));
            Assert.Equal(ProfilePathResolver.ProfilePathEnvironmentVariable, ex.ParamName);
            Assert.Contains(ProfilePathResolver.ProfilePathEnvironmentVariable, ex.Message, StringComparison.Ordinal);
            Assert.Contains(ProfilePathResolver.GetHomeDirectory(), ex.Message, StringComparison.Ordinal);
            Assert.Contains("绝对路径", ex.Message, StringComparison.Ordinal);
        }

        // 使用 .. 但仍留在主目录内时允许解析。
        var insideHome = Path.Combine("llcom-robust", "..", "llcom-profile");
        Assert.Equal(
            WithSeparator(Path.GetFullPath(Path.Combine(ProfilePathResolver.GetHomeDirectory(), insideHome))),
            ProfilePathResolver.Resolve("/tmp/llcom", insideHome, "/unused", true, isRunningAsRoot: false));
    }

    [Fact]
    public void Resolve_InjectedRootAndSystemPrefix_FallBackToUserDataRoot()
    {
        var app = NewTempDir("writable-app");
        var userDataRoot = NewTempDir("userdata");
        var fallback = WithSeparator(Path.Combine(userDataRoot, "llcom"));
        try
        {
            // 5 参重载注入 isRunningAsRoot，不依赖进程真实 euid。
            Assert.Equal(
                IsUnix ? fallback : WithSeparator(app),
                ProfilePathResolver.Resolve(app, null, userDataRoot, isAppPathWritable: true, isRunningAsRoot: true));
            Assert.Equal(
                WithSeparator(app),
                ProfilePathResolver.Resolve(app, null, userDataRoot, isAppPathWritable: true, isRunningAsRoot: false));

            if (IsUnix)
            {
                foreach (var prefix in new[]
                {
                    "/usr", "/usr/lib/llcom", "/opt", "/opt/llcom", "/Applications", "/Applications/llcom.app",
                })
                {
                    Assert.True(ProfilePathResolver.IsSystemInstallPath(prefix), prefix);
                    Assert.Equal(fallback, ProfilePathResolver.Resolve(
                        prefix, null, userDataRoot, isAppPathWritable: true, isRunningAsRoot: false));
                }

                // 显式绝对路径覆盖优先于 root 与系统安装前缀。
                Assert.Equal(WithSeparator(app), ProfilePathResolver.Resolve(
                    "/usr/lib/llcom", app, userDataRoot, isAppPathWritable: true, isRunningAsRoot: true));
            }
        }
        finally
        {
            CleanupDir(app);
            CleanupDir(userDataRoot);
        }
    }

    [Fact]
    public void ProfileInitializer_SamePath_DistinguishesCaseAliasesOnCaseSensitiveDirectory()
    {
        var samePath = GetSamePathMethod();
        var baseDir = NewTempDir("case-alias");
        var exact = Path.Combine(baseDir, "AppDir");
        var alias = Path.Combine(baseDir, "appdir");
        try
        {
            Directory.CreateDirectory(exact);
            var caseSensitiveVolume = !Directory.Exists(alias);
            if (caseSensitiveVolume) Directory.CreateDirectory(alias);

            // 大小写敏感卷上别名是不同目录；大小写不敏感卷上指向同一目录。
            Assert.Equal(!caseSensitiveVolume, InvokeSamePath(samePath, exact, alias));
            Assert.True(InvokeSamePath(samePath, exact + Path.DirectorySeparatorChar, exact));

            var missingParent = Path.Combine(baseDir, $"missing-{Guid.NewGuid():N}");
            Assert.False(InvokeSamePath(samePath, Path.Combine(missingParent, "Foo"), Path.Combine(missingParent, "foo")));
        }
        finally
        {
            CleanupDir(baseDir);
        }
    }

    [Fact]
    public void ProfileInitializer_SamePath_TreatsSymbolicLinksAsEquivalent()
    {
        if (!IsUnix) return;
        var samePath = GetSamePathMethod();
        var baseDir = NewTempDir("symlink-alias");
        var real = Path.Combine(baseDir, "Real");
        var link = Path.Combine(baseDir, "Link");
        try
        {
            var coreDir = Path.Combine(real, "core_script");
            Directory.CreateDirectory(coreDir);
            Directory.CreateSymbolicLink(link, real);
            var realFile = Path.Combine(coreDir, "head.lua");
            File.WriteAllText(realFile, "-- real");

            Assert.True(InvokeSamePath(samePath, real, link));
            Assert.True(InvokeSamePath(samePath, real + Path.DirectorySeparatorChar, link));
            Assert.True(InvokeSamePath(samePath, coreDir, Path.Combine(link, "core_script")));
            Assert.True(InvokeSamePath(samePath, realFile, Path.Combine(link, "core_script", "head.lua")));
            Assert.False(InvokeSamePath(samePath, realFile, Path.Combine(coreDir, "other.lua")));
        }
        finally
        {
            CleanupDir(baseDir);
        }
    }

    [Fact]
    public void WorkflowTextAssertions_AreInvariantAcrossCrlfAndLfCheckouts()
    {
        var lines = new[]
        {
            "name: Build Arc",
            "permissions:",
            "  contents: read",
            "jobs:",
            "  build:",
            "    steps:",
            "      - name: Test",
        };
        var lf = string.Join("\n", lines) + "\n";
        var crlf = string.Join("\r\n", lines) + "\r\n";

        Assert.Equal(lf, NormalizeLineEndings(lf));
        Assert.Equal(lf, NormalizeLineEndings(crlf));

        foreach (var raw in new[] { lf, crlf })
        {
            var normalized = NormalizeLineEndings(raw);
            Assert.Contains("permissions:\n  contents: read", normalized, StringComparison.Ordinal);
            Assert.Contains("      - name: Test\n", normalized, StringComparison.Ordinal);
            Assert.Equal(lines, normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }
    }
}

/// <summary>
/// 仅含编译产物、无源码仓库的目录布局下的纯运行时自证测试：
/// 不调用 FindRepoRoot / ReadSource，直接以复制出的程序集目录作为受控临时目录验证核心 API。
/// </summary>
public sealed class CompiledArtifactOnlyRuntimeTests
{
    private static string WithSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static void CleanupDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    private static bool TryFindRepoRoot(string start)
    {
        // 模拟 FindRepoRoot 的向上查找，但限定在受控临时目录树内，避免宿主机 TEMP 位置差异。
        var tempRoot = Path.GetFullPath(Path.GetTempPath())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "llcom.Arc", "llcom.Arc.csproj")))
                return true;
            if (string.Equals(dir.FullName, tempRoot, StringComparison.OrdinalIgnoreCase))
                break;
            dir = dir.Parent;
        }
        return false;
    }

    [Fact]
    public void PureRuntimeApis_WorkInCompiledArtifactOnlyDirectory()
    {
        var assemblyPath = typeof(ProfilePathResolver).Assembly.Location;
        Assert.True(File.Exists(assemblyPath), "compiled llcom.Arc assembly must exist");

        var artifactDir = Path.Combine(Path.GetTempPath(), $"llcom-artifact-only-{Guid.NewGuid():N}");
        var userDataRoot = Path.Combine(Path.GetTempPath(), $"llcom-artifact-userdata-{Guid.NewGuid():N}");
        var profile = Path.Combine(Path.GetTempPath(), $"llcom-artifact-profile-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(artifactDir);
            Directory.CreateDirectory(userDataRoot);
            File.Copy(assemblyPath, Path.Combine(artifactDir, Path.GetFileName(assemblyPath)));

            // 布局中只有编译产物：既无 .cs 源文件，也无 .sln/.csproj 可供 FindRepoRoot 定位。
            Assert.Single(Directory.EnumerateFiles(artifactDir));
            Assert.Empty(Directory.EnumerateFiles(artifactDir, "*.cs", SearchOption.AllDirectories));
            Assert.False(TryFindRepoRoot(artifactDir), "artifact-only layout must not look like a source checkout");

            Assert.Equal(WithSeparator(artifactDir), ProfilePathResolver.Resolve(
                artifactDir, null, userDataRoot, isAppPathWritable: true, isRunningAsRoot: false));

            var lockPath = Path.Combine(artifactDir, "lock");
            Assert.True(Global.TryAcquireLockAt(lockPath, out var error));
            Assert.True(string.IsNullOrWhiteSpace(error));
            if (File.Exists(lockPath))
            {
                var pid = Global.TryParseLockPid(File.ReadAllText(lockPath));
                if (!pid.HasValue || pid.Value == Environment.ProcessId)
                    File.Delete(lockPath);
            }

            ProfileInitializer.EnsureInitialized(artifactDir, profile);
            Assert.True(Directory.Exists(Path.Combine(profile, "core_script")));
        }
        finally
        {
            CleanupDir(artifactDir);
            CleanupDir(userDataRoot);
            CleanupDir(profile);
        }
    }
}
