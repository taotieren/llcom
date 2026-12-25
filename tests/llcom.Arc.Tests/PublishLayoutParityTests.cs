using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// llcom.Arc 打包布局对齐旧版 llcom（.github/workflows/build.yml）：
/// 清理 xml/pdb/config、校验外置资源、生成 temp/llcom_arc.zip、上传 Artifacts 与 tag Release 附件。
/// </summary>
public sealed class PublishLayoutParityTests
{
    [Fact]
    public void PublishScript_CleansDebugFiles_WithoutTouchingExternalAssets()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains(
            @"find ""$OUT_DIR"" -maxdepth 1 -type f \( -name '*.xml' -o -name '*.pdb' -o -name '*.config' \) -delete",
            script,
            StringComparison.Ordinal);
        Assert.Contains("REQUIRED_ASSETS=(", script, StringComparison.Ordinal);
        Assert.Contains("\"core_script/head.lua\"", script, StringComparison.Ordinal);
        Assert.Contains("\"Languages/en-US.json\"", script, StringComparison.Ordinal);
        Assert.Contains("\"LICENSE\"", script, StringComparison.Ordinal);
        Assert.Contains("\"THIRD-PARTY-NOTICES.txt\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("libusb-1.0-x", script, StringComparison.Ordinal);
        Assert.Contains("\"llcom.desktop\"", script, StringComparison.Ordinal);
        Assert.Contains("\"icons/llcom.ico\"", script, StringComparison.Ordinal);
        Assert.Contains("\"icons/llcom.icns\"", script, StringComparison.Ordinal);
        Assert.Contains("\"icons/llcom.png\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_GeneratesPortableZip_WithFilesAtArchiveRoot()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("ZIP_FILE=\"$ZIP_DIR/${ZIP_NAME:-llcom_arc.zip}\"", script, StringComparison.Ordinal);
        Assert.Contains("mkdir -p \"$ZIP_DIR\"", script, StringComparison.Ordinal);
        Assert.Contains("(cd \"$OUT_DIR\" && zip -q -r \"$ZIP_FILE\" .)", script, StringComparison.Ordinal);
        Assert.Contains("echo \"Target RID: $RID\"", script, StringComparison.Ordinal);
        Assert.Contains("echo \"Published executable: $BIN\"", script, StringComparison.Ordinal);
        Assert.Contains("echo \"External assets:      $OUT_DIR", script, StringComparison.Ordinal);
        Assert.Contains("echo \"Package zip:          $ZIP_FILE\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_DetectsPlatformRid_IncludingWindowsGitBash()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("RID=\"${RID:-}\"", script, StringComparison.Ordinal);
        Assert.Contains("aarch64|arm64) RID=\"linux-arm64\" ;;", script, StringComparison.Ordinal);
        Assert.Contains("*) RID=\"linux-x64\" ;;", script, StringComparison.Ordinal);
        Assert.Contains("arm64) RID=\"osx-arm64\" ;;", script, StringComparison.Ordinal);
        Assert.Contains("*) RID=\"osx-x64\" ;;", script, StringComparison.Ordinal);
        Assert.Contains("MINGW*|MSYS*|CYGWIN*) RID=\"win-x64\" ;;", script, StringComparison.Ordinal);
        Assert.Contains("linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64)", script, StringComparison.Ordinal);
        Assert.Contains("-r \"$RID\" \\", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_ValidatesZipName_AndAllowsSimpleFilenameOverride()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("if [[ -n \"${ZIP_NAME:-}\" ]]; then", script, StringComparison.Ordinal);
        Assert.Contains("\"$ZIP_NAME\" == */*", script, StringComparison.Ordinal);
        Assert.Contains("\"$ZIP_NAME\" == *\\\\*", script, StringComparison.Ordinal);
        Assert.Contains("^[A-Za-z0-9._-]+$", script, StringComparison.Ordinal);
        Assert.Contains("Invalid ZIP_NAME:", script, StringComparison.Ordinal);
        Assert.Contains("exit 1", script, StringComparison.Ordinal);
        Assert.Contains("ZIP_FILE=\"$ZIP_DIR/${ZIP_NAME:-llcom_arc.zip}\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWorkflow_UploadsArtifacts_AndAttachesZipOnTag()
    {
        var workflow = ReadRepoFile(".github/workflows/build-arc.yml");

        Assert.Equal(2, CountOccurrences(workflow, "- \"llcom.Arc.sln\""));
        Assert.Contains("uses: actions/upload-artifact@v4", workflow, StringComparison.Ordinal);
        Assert.Contains("path: dist/llcom/", workflow, StringComparison.Ordinal);
        Assert.Contains("uses: softprops/action-gh-release@v2", workflow, StringComparison.Ordinal);
        Assert.Contains("startsWith(github.ref, 'refs/tags/')", workflow, StringComparison.Ordinal);
        Assert.Contains("GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}", workflow, StringComparison.Ordinal);

        Assert.DoesNotContain("changelog.html", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("autoUpdate.xml", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("Upload to COS", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_DocumentsLegacyAlignedPackaging_AndAutoUpdateDifference()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains("## 打包", readme, StringComparison.Ordinal);
        Assert.Contains("*.xml", readme, StringComparison.Ordinal);
        Assert.Contains("*.pdb", readme, StringComparison.Ordinal);
        Assert.Contains("*.config", readme, StringComparison.Ordinal);
        Assert.Contains("REQUIRED_ASSETS", readme, StringComparison.Ordinal);
        Assert.Contains("temp/llcom_arc.zip", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_linux_x64", readme, StringComparison.Ordinal);
        Assert.Contains("changelog.html", readme, StringComparison.Ordinal);
        Assert.Contains("autoUpdate.xml", readme, StringComparison.Ordinal);
        Assert.Contains("不自动下载安装更新包", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_DocumentsCrossPlatformRid_AndZipNameOverride()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains("RID=linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64", readme, StringComparison.Ordinal);
        Assert.Contains("ZIP_NAME=...", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_linux_x64.*", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_linux_arm64.*", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_osx_arm64.*", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_osx_x64.*", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_win_x64.*", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_win_arm64.*", readme, StringComparison.Ordinal);
        Assert.Contains("bash scripts/publish-arc.sh", readme, StringComparison.Ordinal);
        Assert.Contains("Git Bash", readme, StringComparison.Ordinal);
        Assert.Contains("build-arc.yml", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyWorkflow_MarksAreMirroredByArcPackaging()
    {
        var legacy = ReadRepoFile(".github/workflows/build.yml");
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("del /q *.xml", legacy, StringComparison.Ordinal);
        Assert.Contains("del /q *.pdb", legacy, StringComparison.Ordinal);
        Assert.Contains("del /q *.config", legacy, StringComparison.Ordinal);
        Assert.Contains("name: llcom_x64", legacy, StringComparison.Ordinal);
        Assert.Contains("temp/llcom.zip", legacy, StringComparison.Ordinal);
        Assert.Contains("uses: softprops/action-gh-release@v2", legacy, StringComparison.Ordinal);

        Assert.Contains("-name '*.xml'", script, StringComparison.Ordinal);
        Assert.Contains("-name '*.pdb'", script, StringComparison.Ordinal);
        Assert.Contains("-name '*.config'", script, StringComparison.Ordinal);
        Assert.Contains("ZIP_FILE=\"$ZIP_DIR/${ZIP_NAME:-llcom_arc.zip}\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_ValidatesNet11RuntimeAndSdk_AndRejectsRuntimeSettings()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("--list-runtimes", script, StringComparison.Ordinal);
        Assert.Contains("Microsoft.NETCore.App 11\\.", script, StringComparison.Ordinal);
        Assert.Contains("--list-sdks", script, StringComparison.Ordinal);
        Assert.Contains("^11\\.", script, StringComparison.Ordinal);
        Assert.Contains("settings.json*", script, StringComparison.Ordinal);
        Assert.Contains("LLCOM_PROFILE_PATH", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_GeneratesThirdPartyNoticesFromLocalNuspec()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("THIRD-PARTY-NOTICES.txt", script, StringComparison.Ordinal);
        Assert.Contains("NUGET_CACHE=\"${NUGET_PACKAGES:-$HOME/.nuget/packages}\"", script, StringComparison.Ordinal);
        Assert.Contains("ASSETS_JSON=\"$ROOT/llcom.Arc/obj/project.assets.json\"", script, StringComparison.Ordinal);
        Assert.Contains(".nuspec", script, StringComparison.Ordinal);
        Assert.Contains("<PackageReference Include=", script, StringComparison.Ordinal);
        Assert.Contains("SPDX-License:", script, StringComparison.Ordinal);
        Assert.Contains("Project URL:", script, StringComparison.Ordinal);
        Assert.Contains("Copyright:", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_UsesPowerShellCompressArchiveOnWindows_AndFiltersRidMetadata()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("MINGW*|MSYS*|CYGWIN*)", script, StringComparison.Ordinal);
        Assert.Contains("powershell -NoProfile -Command", script, StringComparison.Ordinal);
        Assert.Contains("Compress-Archive", script, StringComparison.Ordinal);
        Assert.Contains("ZIP_VIEW=", script, StringComparison.Ordinal);
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(Path.Combine(
            FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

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
