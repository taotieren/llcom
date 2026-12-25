using System.Text.RegularExpressions;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 校验 Windows NSIS 安装器契约、六套 RID 矩阵、版本单一来源与遗留 DLL 清理。
/// 仅做脚本与工作流的静态断言，不依赖 Windows 独有工具。
/// </summary>
public sealed class WindowsPackagingTests
{
    private const string InstallerScript = "scripts/package-arc-windows.ps1";
    private const string Workflow = ".github/workflows/build-arc.yml";
    private const string Readme = "llcom.Arc/README.md";

    [Fact]
    public void WindowsInstallerScript_ExistsAndTargetsWinX64AndWinArm64()
    {
        var script = ReadRepoFile(InstallerScript);

        Assert.Contains("[CmdletBinding()]", script, StringComparison.Ordinal);
        Assert.Contains("[string]$Rid = ''", script, StringComparison.Ordinal);
        Assert.Contains("$Rid -notin @('win-x64', 'win-arm64')", script, StringComparison.Ordinal);
        Assert.Contains("$InstallerName = \"llcom_arc_win_${Arch}.exe\"", script, StringComparison.Ordinal);
        Assert.Contains("$Arch = if ($Rid -eq 'win-arm64') { 'arm64' } else { 'x64' }", script, StringComparison.Ordinal);
        Assert.Contains("Assert-PeMachine", script, StringComparison.Ordinal);
        Assert.Contains("0xAA64", script, StringComparison.Ordinal);
        Assert.Contains("0x8664", script, StringComparison.Ordinal);
        Assert.Contains("runtimes/$Rid/native/libusb-1.0.dll", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsInstallerScript_UsesNsisWithChocoFallback()
    {
        var script = ReadRepoFile(InstallerScript);

        Assert.Contains("Find-Makensis", script, StringComparison.Ordinal);
        Assert.Contains("choco install nsis -y", script, StringComparison.Ordinal);
        Assert.Contains("& $Makensis", script, StringComparison.Ordinal);
        Assert.Contains("!include \"MUI2.nsh\"", script, StringComparison.Ordinal);
        Assert.Contains("SetCompressor /SOLID lzma", script, StringComparison.Ordinal);
        Assert.Contains("RequestExecutionLevel user", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsInstallerScript_InstallsPerUserReadOnlyWithShortcutsAndUninstallRegistration()
    {
        var script = ReadRepoFile(InstallerScript);

        Assert.Contains("InstallDir \"$LOCALAPPDATA\\Programs\\llcom\"", script, StringComparison.Ordinal);
        Assert.Contains("SetShellVarContext current", script, StringComparison.Ordinal);
        Assert.Contains("CreateShortcut \"$SMPROGRAMS\\LLCOM\\LLCOM.lnk\"", script, StringComparison.Ordinal);
        Assert.Contains("CreateShortcut \"$DESKTOP\\LLCOM.lnk\"", script, StringComparison.Ordinal);
        Assert.Contains("WriteRegStr HKCU \"${UNINSTKEY}\" \"DisplayName\" \"LLCOM\"", script, StringComparison.Ordinal);
        Assert.Contains("WriteRegStr HKCU \"${UNINSTKEY}\" \"UninstallString\"", script, StringComparison.Ordinal);
        Assert.Contains("WriteRegStr HKCU \"${UNINSTKEY}\" \"DisplayVersion\" \"__VERSION__\"", script, StringComparison.Ordinal);
        Assert.Contains("WriteUninstaller \"$INSTDIR\\uninstall.exe\"", script, StringComparison.Ordinal);

        // 安装目录只读以触发 ProfilePath 用户数据分流；卸载时先恢复写权限再清理快捷方式，保留用户配置。
        Assert.Contains("icacls \"$INSTDIR\" /deny *S-1-5-32-545:(OI)(CI)(W)", script, StringComparison.Ordinal);
        Assert.Contains("icacls \"$INSTDIR\" /remove:d *S-1-5-32-545 /t", script, StringComparison.Ordinal);
        Assert.Contains("Delete \"$SMPROGRAMS\\LLCOM\\LLCOM.lnk\"", script, StringComparison.Ordinal);
        Assert.Contains("Delete \"$DESKTOP\\LLCOM.lnk\"", script, StringComparison.Ordinal);
        Assert.Contains("DeleteRegKey HKCU \"${UNINSTKEY}\"", script, StringComparison.Ordinal);
        Assert.Contains("RMDir /r \"$INSTDIR\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Remove-Item \"$LOCALAPPDATA\\llcom\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsInstallerScript_ReadsVersionFromCsproj_AndGuardsRuntimeSettings()
    {
        var script = ReadRepoFile(InstallerScript);

        Assert.Contains("<Version>([^<]+)</Version>", script, StringComparison.Ordinal);
        Assert.Contains("settings.json*", script, StringComparison.Ordinal);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", script, StringComparison.Ordinal);
        Assert.Contains("VIProductVersion", script, StringComparison.Ordinal);
        Assert.DoesNotContain("'1.1.4.2'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_DocumentsWindowsInstallerVersusPortableZip_AndUserDataDirectory()
    {
        var readme = ReadRepoFile(Readme);

        Assert.Contains("scripts/package-arc-windows.ps1", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_win_x64.exe", readme, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_win_arm64.exe", readme, StringComparison.Ordinal);
        Assert.Contains("%LOCALAPPDATA%\\Programs\\llcom", readme, StringComparison.Ordinal);
        Assert.Contains("%LOCALAPPDATA%\\llcom", readme, StringComparison.Ordinal);
        Assert.Contains("便携 zip", readme, StringComparison.Ordinal);
        Assert.Contains("应用和功能", readme, StringComparison.Ordinal);
        Assert.Contains("不删除", readme, StringComparison.Ordinal);
        Assert.Contains("choco install nsis -y", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionSingleSource_CsprojMetainfoAndCiTagCheckAgree()
    {
        var csproj = ReadRepoFile("llcom.Arc/llcom.Arc.csproj");
        var metainfo = ReadRepoFile("llcom.Arc/Assets/Packaging/llcom.metainfo.xml");
        var workflow = ReadRepoFile(Workflow);

        var match = Regex.Match(csproj, @"<Version>([^<]+)</Version>");
        Assert.True(match.Success);
        var version = match.Groups[1].Value;
        Assert.Equal("1.1.4.2", version);
        Assert.Contains($"<release version=\"{version}\"", metainfo, StringComparison.Ordinal);
        Assert.Contains("GITHUB_REF_NAME", workflow, StringComparison.Ordinal);
        Assert.Contains("TAG_VERSION=\"${GITHUB_REF_NAME#v}\"", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void RidMatrix_CoversSixTargets_WithRidAdaptivePackaging()
    {
        var workflow = ReadRepoFile(Workflow);

        foreach (var rid in new[]
                 {
                     "linux-x64", "linux-arm64", "osx-arm64", "osx-x64", "win-x64", "win-arm64"
                 })
        {
            Assert.Contains($"rid: {rid}", workflow, StringComparison.Ordinal);
        }
        Assert.Contains("ubuntu-24.04-arm", workflow, StringComparison.Ordinal);
        Assert.Contains("macos-15-intel", workflow, StringComparison.Ordinal);
        Assert.Contains("ubuntu-latest", workflow, StringComparison.Ordinal);
        Assert.Contains("release-artifacts/*/*.exe", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyLibusbDlls_AreAbsentFromRepoAndAllPackagingContracts()
    {
        var root = FindRepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "llcom.Arc/Assets/DefaultFiles/libusb-1.0-x64.dll")));
        Assert.False(File.Exists(Path.Combine(root, "llcom.Arc/Assets/DefaultFiles/libusb-1.0-x86.dll")));

        foreach (var relativePath in new[]
                 {
                     "scripts/publish-arc.sh",
                     "scripts/package-arc-linux.sh",
                     "scripts/package-arc-macos.sh",
                     InstallerScript,
                     Readme,
                     Workflow,
                 })
        {
            var content = ReadRepoFile(relativePath);
            Assert.DoesNotContain("libusb-1.0-x64.dll", content, StringComparison.Ordinal);
            Assert.DoesNotContain("libusb-1.0-x86.dll", content, StringComparison.Ordinal);
        }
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
