using System.Diagnostics;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// llcom 与 llcom.Arc 使用各自独立的解决方案文件，避免 Arc 项目混入旧版 sln。
/// </summary>
public sealed class SolutionIsolationTests
{
    private const string SdkProjectTypeGuid = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}";

    [Fact]
    public void LegacySolution_DoesNotReferenceArcProjects()
    {
        var sln = ReadRepoFile("llcom.sln");
        var projects = ProjectLines(sln);

        Assert.Contains(projects, line => line.Contains("llcom\\llcom.csproj", StringComparison.Ordinal));
        Assert.Contains(projects, line => line.Contains("WapProj\\WapProj.wapproj", StringComparison.Ordinal));
        Assert.DoesNotContain(projects, line => line.Contains("llcom.Arc", StringComparison.Ordinal));
        Assert.DoesNotContain("llcom.Arc", sln, StringComparison.Ordinal);
    }

    [Fact]
    public void ArcSolution_ContainsOnlyArcAndItsTests()
    {
        var sln = ReadRepoFile("llcom.Arc.sln");
        var projects = ProjectLines(sln);

        Assert.Equal(2, projects.Count);
        Assert.Contains(projects, line =>
            line.Contains($"\"{SdkProjectTypeGuid}\"", StringComparison.Ordinal) &&
            line.Contains("\"llcom.Arc\"", StringComparison.Ordinal) &&
            line.Contains("llcom.Arc\\llcom.Arc.csproj", StringComparison.Ordinal));
        Assert.Contains(projects, line =>
            line.Contains($"\"{SdkProjectTypeGuid}\"", StringComparison.Ordinal) &&
            line.Contains("\"llcom.Arc.Tests\"", StringComparison.Ordinal) &&
            line.Contains("tests\\llcom.Arc.Tests\\llcom.Arc.Tests.csproj", StringComparison.Ordinal));
        Assert.DoesNotContain("llcom\\llcom.csproj", sln, StringComparison.Ordinal);
        Assert.DoesNotContain("WapProj", sln, StringComparison.Ordinal);
    }

    [Fact]
    public void ArcSolution_MapsDebugAndReleaseAnyCpuForBothProjects()
    {
        var sln = ReadRepoFile("llcom.Arc.sln");

        foreach (var guid in ProjectGuids(sln))
        {
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                Assert.Contains($"{guid}.{configuration}|Any CPU.ActiveCfg = {configuration}|Any CPU", sln, StringComparison.Ordinal);
                Assert.Contains($"{guid}.{configuration}|Any CPU.Build.0 = {configuration}|Any CPU", sln, StringComparison.Ordinal);
            }
        }

        Assert.DoesNotContain("|x64", sln, StringComparison.Ordinal);
        Assert.DoesNotContain("|x86", sln, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetSlnList_ResolvesTwoArcProjects()
    {
        var root = FindRepoRoot();
        var psi = new ProcessStartInfo("dotnet", "sln llcom.Arc.sln list")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(psi);
        Assert.NotNull(process);
        var output = process!.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"dotnet sln list failed: {error}");
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Replace('\\', '/'))
            .ToList();

        Assert.Contains("llcom.Arc/llcom.Arc.csproj", lines);
        Assert.Contains("tests/llcom.Arc.Tests/llcom.Arc.Tests.csproj", lines);
        Assert.DoesNotContain(lines, line => line.Contains("llcom/llcom.csproj", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("WapProj", StringComparison.Ordinal));
    }

    private static List<string> ProjectLines(string sln) =>
        sln.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("Project(", StringComparison.Ordinal))
            .ToList();

    private static List<string> ProjectGuids(string sln)
    {
        var guids = new List<string>();
        foreach (var line in ProjectLines(sln))
        {
            var start = line.LastIndexOf("\"{", StringComparison.Ordinal);
            if (start < 0) continue;
            var end = line.IndexOf('}', start);
            if (end > start) guids.Add(line.Substring(start + 1, end - start));
        }
        return guids;
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(Path.Combine(
            FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "llcom.Arc", "llcom.Arc.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
