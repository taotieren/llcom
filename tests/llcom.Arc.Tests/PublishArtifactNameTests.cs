using System.Diagnostics;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 编译产物名称对齐旧版 llcom：csproj、发布脚本、CI、README、User-Agent 与 .gitignore
/// 不再使用 llcom-arc 产物名，且不能忽略仓库根目录已有的 llcom/ 源码目录。
/// </summary>
public sealed class PublishArtifactNameTests
{
    [Theory]
    [InlineData("llcom.Arc/llcom.Arc.csproj")]
    [InlineData("scripts/publish-arc.sh")]
    [InlineData(".github/workflows/build-arc.yml")]
    [InlineData("llcom.Arc/README.md")]
    [InlineData("llcom.Arc/Views/AboutPage.cs")]
    [InlineData("llcom.Arc/Views/OnlineScriptsPage.cs")]
    [InlineData(".gitignore")]
    public void PublishRelatedFiles_DoNotUseLegacyArcArtifactName(string relativePath)
    {
        Assert.DoesNotContain("llcom-arc", ReadRepoFile(relativePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Csproj_UsesLlcomAssemblyName_AndKeepsArcProjectMetadata()
    {
        var csproj = ReadRepoFile("llcom.Arc/llcom.Arc.csproj");

        Assert.Contains("<AssemblyName>llcom</AssemblyName>", csproj, StringComparison.Ordinal);
        Assert.Contains("<ApplicationTitle>llcom</ApplicationTitle>", csproj, StringComparison.Ordinal);
        Assert.Contains("<Product>LLCOM</Product>", csproj, StringComparison.Ordinal);
        Assert.Contains("<Version>1.1.4.2</Version>", csproj, StringComparison.Ordinal);
        Assert.Contains("<RootNamespace>Llcom.Arc</RootNamespace>", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_OutputsDistLlcom_AndCreatesNoRootLauncherLink()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("OUT_DIR=\"${1:-$ROOT/dist/llcom}\"", script, StringComparison.Ordinal);
        Assert.Contains("BIN=\"$OUT_DIR/llcom\"", script, StringComparison.Ordinal);
        Assert.Contains("[[ -f \"$BIN\" ]] || BIN=\"$OUT_DIR/llcom.exe\"", script, StringComparison.Ordinal);
        Assert.Contains("echo \"Published executable: $BIN\"", script, StringComparison.Ordinal);
        Assert.Contains("echo \"External assets:      $OUT_DIR", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ln -sfn", script, StringComparison.Ordinal);
        Assert.DoesNotContain("LINK_NAME", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWorkflow_ChecksPublishedDistLlcomExecutable()
    {
        var workflow = ReadRepoFile(".github/workflows/build-arc.yml");

        Assert.Contains("bash scripts/publish-arc.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("./dist/llcom/llcom --check", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_DocumentsDistLlcom_AndExplainsMissingRootLink()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains("dist/llcom/llcom", readme, StringComparison.Ordinal);
        Assert.Contains("llcom/", readme, StringComparison.Ordinal);
        Assert.Contains("不再创建根目录入口链接", readme, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("llcom.Arc/Views/AboutPage.cs")]
    [InlineData("llcom.Arc/Views/OnlineScriptsPage.cs")]
    public void HttpUserAgent_MatchesLegacyLlcom(string relativePath)
    {
        var source = ReadRepoFile(relativePath);
        Assert.Contains("\"llcom\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void GitIgnore_IgnoresPublishOutput_ButNotLegacyLlcomSourceDirectory()
    {
        var root = FindRepoRoot();
        var gitIgnore = File.ReadAllText(Path.Combine(root, ".gitignore"));

        Assert.Contains("/dist/", gitIgnore, StringComparison.Ordinal);
        Assert.Contains("/llcom.exe", gitIgnore, StringComparison.Ordinal);

        var ignoreLines = gitIgnore.Split('\n').Select(line => line.Trim()).ToList();
        Assert.DoesNotContain(ignoreLines, line => line is "/llcom" or "/llcom/" or "llcom/" or "llcom");

        if (!Directory.Exists(Path.Combine(root, ".git"))) return;

        var psi = new ProcessStartInfo("git", "check-ignore -q llcom/Tools/Global.cs")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = Process.Start(psi);
        Assert.NotNull(process);
        process!.WaitForExit();
        Assert.NotEqual(0, process.ExitCode);
    }

    [Fact]
    public void MacOsBundleName_IsLlcomApp_WhileArtifactsKeepPlatformSuffix()
    {
        var script = ReadRepoFile("scripts/package-arc-macos.sh");

        Assert.Contains("APP=\"$WORK/llcom.app\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("llcom_arc_osx_arm64.app", script, StringComparison.Ordinal);
        Assert.Contains("DMG_FILE=\"$OUT_DIR/llcom_arc_${ARTIFACT_RID}.dmg\"", script, StringComparison.Ordinal);
        Assert.Contains("PKG_FILE=\"$OUT_DIR/llcom_arc_${ARTIFACT_RID}.pkg\"", script, StringComparison.Ordinal);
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
