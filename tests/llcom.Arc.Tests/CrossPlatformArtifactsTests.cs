using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 校验 build-arc.yml 为 win / linux / macos 三平台分别产出 zip 并在 tag 时汇总发布。
/// 只做 YAML 文本断言，避免引入 YAML 解析依赖。
/// </summary>
public sealed class CrossPlatformArtifactsTests
{
    private static readonly (string Os, string Rid, string Artifact)[] Platforms =
    [
        ("ubuntu-latest", "linux-x64", "llcom_arc_linux_x64"),
        ("ubuntu-24.04-arm", "linux-arm64", "llcom_arc_linux_arm64"),
        ("macos-latest", "osx-arm64", "llcom_arc_osx_arm64"),
        ("macos-15-intel", "osx-x64", "llcom_arc_osx_x64"),
        ("windows-latest", "win-x64", "llcom_arc_win_x64"),
        ("windows-latest", "win-arm64", "llcom_arc_win_arm64"),
    ];

    [Fact]
    public void BuildMatrix_UsesIncludeWithRidAndArtifactForEveryPlatform()
    {
        var workflow = ReadWorkflow();
        var buildJob = GetJobBlock(workflow, "  build:");

        Assert.Contains("fail-fast: false", buildJob, StringComparison.Ordinal);
        Assert.Contains("      matrix:", buildJob, StringComparison.Ordinal);
        Assert.Contains("        include:", buildJob, StringComparison.Ordinal);

        var entries = GetIncludeEntries(buildJob);
        Assert.Equal(Platforms.Length, entries.Count);

        foreach (var (os, rid, artifact) in Platforms)
        {
            Assert.Contains(entries, entry =>
                entry.Contains($"- os: {os}", StringComparison.Ordinal) &&
                entry.Contains($"rid: {rid}", StringComparison.Ordinal) &&
                entry.Contains($"artifact: {artifact}", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PublishStep_RunsOnAllPlatforms_WithRidZipNameAndPlatformCheck()
    {
        var workflow = ReadWorkflow();
        var step = GetStepBlock(workflow, "      - name: Publish and verify external assets");

        Assert.Contains("shell: bash", step, StringComparison.Ordinal);
        Assert.Contains("RUN_CHECK: ${{ matrix.check != false }}", step, StringComparison.Ordinal);
        Assert.Contains(
            "RID=${{ matrix.rid }} ZIP_NAME=${{ matrix.artifact }}.zip bash scripts/publish-arc.sh",
            step,
            StringComparison.Ordinal);
        Assert.Contains("if [[ \"${RUN_CHECK}\" == \"true\" ]]; then", step, StringComparison.Ordinal);
        Assert.Contains("if [[ \"${{ runner.os }}\" == \"Windows\" ]]; then", step, StringComparison.Ordinal);
        Assert.Contains("./dist/llcom/llcom.exe --check", step, StringComparison.Ordinal);
        Assert.Contains("./dist/llcom/llcom --check", step, StringComparison.Ordinal);
        Assert.Contains(
            "cp \"temp/${{ matrix.artifact }}.zip\" dist/llcom/",
            step,
            StringComparison.Ordinal);
        Assert.DoesNotContain("if:", step, StringComparison.Ordinal);
    }

    [Fact]
    public void UploadAndTestSteps_RunOnAllPlatforms()
    {
        var workflow = ReadWorkflow();
        var upload = GetStepBlock(workflow, "      - name: Upload Artifacts");
        var test = GetStepBlock(workflow, "      - name: Test");

        Assert.Contains("uses: actions/upload-artifact@v4", upload, StringComparison.Ordinal);
        Assert.Contains("name: ${{ matrix.artifact }}", upload, StringComparison.Ordinal);
        Assert.Contains("path: dist/llcom/", upload, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", upload, StringComparison.Ordinal);

        Assert.Contains(
            "run: dotnet test tests/llcom.Arc.Tests/llcom.Arc.Tests.csproj --configuration Release",
            test,
            StringComparison.Ordinal);
        Assert.DoesNotContain("if:", test, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseJob_DependsOnBuild_AndAttachesAllPlatformZipsOnTag()
    {
        var workflow = ReadWorkflow();
        var buildJob = GetJobBlock(workflow, "  build:");
        var releaseJob = GetJobBlock(workflow, "  release:");

        Assert.Contains("needs: build", releaseJob, StringComparison.Ordinal);
        Assert.Contains("if: startsWith(github.ref, 'refs/tags/')", releaseJob, StringComparison.Ordinal);
        Assert.Contains("runs-on: ubuntu-latest", releaseJob, StringComparison.Ordinal);

        Assert.Contains("uses: actions/download-artifact@v4", releaseJob, StringComparison.Ordinal);
        Assert.Contains("pattern: llcom_arc_*", releaseJob, StringComparison.Ordinal);
        Assert.Contains("path: release-artifacts", releaseJob, StringComparison.Ordinal);
        Assert.Contains("merge-multiple: false", releaseJob, StringComparison.Ordinal);

        Assert.Contains("uses: softprops/action-gh-release@v2", releaseJob, StringComparison.Ordinal);
        Assert.Contains("draft: false", releaseJob, StringComparison.Ordinal);
        Assert.Contains("files: |", releaseJob, StringComparison.Ordinal);
        foreach (var extension in new[] { "*.zip", "*.tar.gz", "*.deb", "*.rpm", "*.dmg", "*.pkg", "*.exe" })
        {
            Assert.Contains(extension, releaseJob, StringComparison.Ordinal);
        }
        Assert.Contains("GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}", releaseJob, StringComparison.Ordinal);

        Assert.DoesNotContain("action-gh-release", buildJob, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflow_HasNoLinuxOnlyPublishGate_OrLegacyAutoUpdatePackaging()
    {
        var workflow = ReadWorkflow();

        Assert.DoesNotContain("if: runner.os == 'Linux'", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("name: llcom_arc_x64", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("temp/llcom_arc.zip", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("changelog.html", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("autoUpdate.xml", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("Upload to COS", workflow, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("push:")]
    [InlineData("pull_request:")]
    public void Triggers_WatchArcSolutionSourcesTestsAndPublishScript(string triggerLine)
    {
        var workflow = ReadWorkflow();
        var trigger = GetTriggerBlock(workflow, $"  {triggerLine}");

        foreach (var path in new[]
                 {
                     "- \"llcom.Arc.sln\"",
                     "- \"llcom.Arc/**\"",
                     "- \"tests/**\"",
                     "- \"scripts/publish-arc.sh\"",
                     "- \".github/workflows/build-arc.yml\"",
                 })
        {
            Assert.Contains(path, trigger, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Workflow_IsolatesCheckProfile_AndVerifiesPublishedArtifacts()
    {
        var workflow = ReadWorkflow();
        var publish = GetStepBlock(workflow, "      - name: Publish and verify external assets");
        var linux = GetStepBlock(workflow, "      - name: Package Linux (tar.gz, deb, rpm)");
        var macos = GetStepBlock(workflow, "      - name: Package macOS (dmg, pkg)");

        Assert.Contains("LLCOM_PROFILE_PATH=", publish, StringComparison.Ordinal);
        Assert.Contains("dist/llcom/settings.json*", publish, StringComparison.Ordinal);

        Assert.Contains("dpkg-deb --contents", linux, StringComparison.Ordinal);
        Assert.Contains("rpm -qplv", linux, StringComparison.Ordinal);
        Assert.Contains("root:root", linux, StringComparison.Ordinal);
        Assert.Contains("hicolor", linux, StringComparison.Ordinal);

        Assert.Contains("pkgutil --payload-files", macos, StringComparison.Ordinal);
        Assert.Contains("llcom.app", macos, StringComparison.Ordinal);
        Assert.Contains("llcom.app/Contents/MacOS/libusb-1.0.0.dylib", macos, StringComparison.Ordinal);
        Assert.Contains("plutil -lint", macos, StringComparison.Ordinal);

        var linuxLibusb = GetStepBlock(workflow, "      - name: Install libusb-1.0-0 for Linux check");
        var check = GetStepBlock(workflow, "      - name: Check");
        Assert.Contains("sudo apt-get update && sudo apt-get install -y libusb-1.0-0", linuxLibusb, StringComparison.Ordinal);
        Assert.True(
            workflow.IndexOf(linuxLibusb, StringComparison.Ordinal) < workflow.IndexOf(check, StringComparison.Ordinal),
            "Linux libusb-1.0-0 must be installed before --check.");
    }

    [Fact]
    public void Workflow_UsesMinimalPermissionsForBuild_AndWriteForRelease()
    {
        var workflow = ReadWorkflow();
        var releaseJob = GetJobBlock(workflow, "  release:");

        Assert.Contains("permissions:\n  contents: read", workflow, StringComparison.Ordinal);
        Assert.Contains("permissions:", releaseJob, StringComparison.Ordinal);
        Assert.Contains("contents: write", releaseJob, StringComparison.Ordinal);
    }

    [Fact]
    public void TagPush_TriggersWorkflow_AndValidatesVersionAgainstCsproj()
    {
        var workflow = ReadWorkflow();
        var push = GetTriggerBlock(workflow, "  push:");
        var tagCheck = GetStepBlock(workflow, "      - name: Verify tag matches csproj Version");

        Assert.Contains("tags:", push, StringComparison.Ordinal);
        Assert.Contains("- \"v*\"", push, StringComparison.Ordinal);
        Assert.Contains("- \"[0-9]*\"", push, StringComparison.Ordinal);
        Assert.Contains("不评估 paths", push, StringComparison.Ordinal);
        Assert.Contains("if: startsWith(github.ref, 'refs/tags/')", tagCheck, StringComparison.Ordinal);
        Assert.Contains("TAG_VERSION=\"${GITHUB_REF_NAME#v}\"", tagCheck, StringComparison.Ordinal);
        Assert.Contains("/<Version>/{print $3; exit}", tagCheck, StringComparison.Ordinal);
        Assert.Contains("llcom.Arc/llcom.Arc.csproj", tagCheck, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageSteps_AreRidDriven_IncludingWindowsInstaller()
    {
        var workflow = ReadWorkflow();
        var linux = GetStepBlock(workflow, "      - name: Package Linux (tar.gz, deb, rpm)");
        var macos = GetStepBlock(workflow, "      - name: Package macOS (dmg, pkg)");
        var windows = GetStepBlock(workflow, "      - name: Package Windows (per-user NSIS installer)");

        Assert.Contains("if: startsWith(matrix.rid, 'linux-')", linux, StringComparison.Ordinal);
        Assert.Contains("RID=${{ matrix.rid }} bash scripts/package-arc-linux.sh", linux, StringComparison.Ordinal);
        Assert.Contains("temp/${{ matrix.artifact }}.deb", linux, StringComparison.Ordinal);
        Assert.Contains("temp/${{ matrix.artifact }}.rpm", linux, StringComparison.Ordinal);

        Assert.Contains("if: startsWith(matrix.rid, 'osx-')", macos, StringComparison.Ordinal);
        Assert.Contains("RID=${{ matrix.rid }} bash scripts/package-arc-macos.sh", macos, StringComparison.Ordinal);
        Assert.Contains("temp/${{ matrix.artifact }}.pkg", macos, StringComparison.Ordinal);

        Assert.Contains("if: startsWith(matrix.rid, 'win-')", windows, StringComparison.Ordinal);
        Assert.Contains("shell: pwsh", windows, StringComparison.Ordinal);
        Assert.Contains("scripts/package-arc-windows.ps1 -Rid ${{ matrix.rid }}", windows, StringComparison.Ordinal);
        Assert.Contains("'${{ matrix.artifact }}.exe'", windows, StringComparison.Ordinal);
        Assert.Contains("Copy-Item -LiteralPath $installer -Destination 'dist/llcom/' -Force", windows, StringComparison.Ordinal);
    }

    private static string ReadWorkflow() =>
        File.ReadAllText(Path.Combine(
            FindRepoRoot(), ".github", "workflows", "build-arc.yml"));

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

    private static List<string> GetIncludeEntries(string buildJob)
    {
        var lines = buildJob.Split('\n');
        var includeIndex = Array.FindIndex(lines, line => line.Trim() == "include:");
        Assert.True(includeIndex >= 0, "matrix.include not found.");

        var entries = new List<string>();
        var current = new List<string>();
        for (var i = includeIndex + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("          - ", StringComparison.Ordinal))
            {
                if (current.Count > 0) entries.Add(string.Join("\n", current));
                current = [line];
            }
            else if (line.StartsWith("            ", StringComparison.Ordinal))
            {
                current.Add(line);
            }
            else
            {
                break;
            }
        }
        if (current.Count > 0) entries.Add(string.Join("\n", current));
        return entries;
    }

    private static string GetJobBlock(string workflow, string heading) =>
        ExtractIndentedSection(workflow, heading, "  ");

    private static string GetTriggerBlock(string workflow, string heading) =>
        ExtractIndentedSection(workflow, heading, "  ");

    private static string ExtractIndentedSection(string workflow, string heading, string indent)
    {
        var lines = workflow.Split('\n');
        var start = Array.FindIndex(lines, line => line == heading);
        Assert.True(start >= 0, $"Section '{heading}' not found.");

        var collected = new List<string> { lines[start] };
        var childIndent = indent + "  ";
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                collected.Add(lines[i]);
                continue;
            }
            if (!lines[i].StartsWith(childIndent, StringComparison.Ordinal))
                break;
            collected.Add(lines[i]);
        }
        return string.Join("\n", collected);
    }

    private static string GetStepBlock(string workflow, string stepLine)
    {
        var lines = workflow.Split('\n');
        var start = Array.FindIndex(lines, line => line == stepLine);
        Assert.True(start >= 0, $"Step '{stepLine}' not found.");

        var collected = new List<string> { lines[start] };
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                collected.Add(lines[i]);
                continue;
            }
            if (!lines[i].StartsWith("        ", StringComparison.Ordinal))
                break;
            collected.Add(lines[i]);
        }
        return string.Join("\n", collected);
    }
}
