using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 校验跨平台图标、desktop/AppStream 元数据与 Linux/macOS 系统安装包打包契约。
/// </summary>
public sealed class PlatformPackagingTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly string[] PackagingAssets =
    [
        "llcom.desktop",
        "llcom.metainfo.xml",
        "icons/llcom.ico",
        "icons/llcom.icns",
        "icons/llcom.png",
        "icons/16x16.png",
        "icons/32x32.png",
        "icons/48x48.png",
        "icons/64x64.png",
        "icons/128x128.png",
    ];

    [Fact]
    public void PackagingAssets_AllExistInRepository()
    {
        foreach (var relativePath in PackagingAssets)
        {
            Assert.True(
                File.Exists(RepoPath($"llcom.Arc/Assets/Packaging/{relativePath}")),
                $"Missing packaging asset: llcom.Arc/Assets/Packaging/{relativePath}");
        }

        Assert.True(File.Exists(RepoPath("llcom/llcom.ico")), "Missing legacy brand icon: llcom/llcom.ico");
    }

    [Fact]
    public void PackagingIco_HasIcoMagicAndMatchesLegacyBrandSource()
    {
        var ico = File.ReadAllBytes(RepoPath("llcom.Arc/Assets/Packaging/icons/llcom.ico"));
        var legacy = File.ReadAllBytes(RepoPath("llcom/llcom.ico"));

        Assert.True(ico.Length >= 4, "llcom.ico is too short.");
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00 }, ico[..4]);
        Assert.Equal(legacy, ico);
    }

    [Fact]
    public void PackagingIcns_HasIcnsMagicAndValidLengthField()
    {
        var icns = File.ReadAllBytes(RepoPath("llcom.Arc/Assets/Packaging/icons/llcom.icns"));

        Assert.True(icns.Length >= 8, "llcom.icns is too short.");
        Assert.Equal("icns", Encoding.ASCII.GetString(icns, 0, 4));
        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(icns.AsSpan(4, 4));
        Assert.True(
            declaredLength >= 8 && declaredLength == (uint)icns.Length,
            $"Invalid icns length field {declaredLength} for file size {icns.Length}.");
    }

    [Theory]
    [InlineData("llcom.png", 256, 256)]
    [InlineData("16x16.png", 16, 16)]
    [InlineData("32x32.png", 32, 32)]
    [InlineData("48x48.png", 48, 48)]
    [InlineData("64x64.png", 64, 64)]
    [InlineData("128x128.png", 128, 128)]
    public void PackagingPng_HasPngMagicAndIhdrDimensionsMatchingFileName(
        string fileName, int expectedWidth, int expectedHeight)
    {
        var png = File.ReadAllBytes(RepoPath($"llcom.Arc/Assets/Packaging/icons/{fileName}"));

        Assert.True(png.Length >= 24, $"{fileName} is too short.");
        Assert.Equal(PngSignature, png[..8]);
        Assert.Equal(13, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8, 4)));
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal((uint)expectedWidth, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal((uint)expectedHeight, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
    }

    [Fact]
    public void DesktopEntry_ContainsRequiredKeys()
    {
        var desktop = ReadRepoFile("llcom.Arc/Assets/Packaging/llcom.desktop");

        Assert.Contains("[Desktop Entry]", desktop, StringComparison.Ordinal);
        Assert.Contains("Type=Application", desktop, StringComparison.Ordinal);
        Assert.Contains("Exec=llcom", desktop, StringComparison.Ordinal);
        Assert.Contains("Icon=llcom", desktop, StringComparison.Ordinal);
        Assert.Contains("Categories=", desktop, StringComparison.Ordinal);
    }

    [Fact]
    public void MetainfoXml_ContainsAppIdAndVersionMatchingCsproj()
    {
        var metainfo = ReadRepoFile("llcom.Arc/Assets/Packaging/llcom.metainfo.xml");
        var csproj = ReadRepoFile("llcom.Arc/llcom.Arc.csproj");
        var version = ExtractCsprojVersion(csproj);

        Assert.Contains("org.chenxuu.llcom", metainfo, StringComparison.Ordinal);
        Assert.Contains($"<release version=\"{version}\"", metainfo, StringComparison.Ordinal);
        Assert.Contains("1.1.4.2", metainfo, StringComparison.Ordinal);
    }

    [Fact]
    public void MetainfoXml_DeclaresAccurateSpdxProjectLicense()
    {
        var metainfo = ReadRepoFile("llcom.Arc/Assets/Packaging/llcom.metainfo.xml");

        Assert.Contains(
            "<project_license>Apache-2.0 AND LGPL-3.0-or-later AND MPL-2.0 AND MIT</project_license>",
            metainfo,
            StringComparison.Ordinal);
        Assert.DoesNotContain("<project_license>MIT</project_license>", metainfo, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectFile_DeclaresApplicationIconAndPackagingAssetMapping()
    {
        var csproj = ReadRepoFile("llcom.Arc/llcom.Arc.csproj");

        Assert.Contains("<ApplicationIcon>", csproj, StringComparison.Ordinal);
        Assert.Contains("Assets/Packaging/icons/llcom.ico", csproj.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Contains("Include=\"Assets\\Packaging", csproj.Replace('/', '\\'), StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_RequiresAllPackagingAssets()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        foreach (var relativePath in PackagingAssets)
        {
            Assert.Contains($"\"{relativePath}\"", script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LinuxPackageScript_UsesDpkgAndRpmbuildWithFhsPaths()
    {
        var script = ReadRepoFile("scripts/package-arc-linux.sh");

        Assert.Contains("dpkg-deb", script, StringComparison.Ordinal);
        Assert.Contains("rpmbuild", script, StringComparison.Ordinal);
        Assert.Contains("usr/share/applications/llcom.desktop", script, StringComparison.Ordinal);
        Assert.Contains("usr/share/icons/hicolor", script, StringComparison.Ordinal);
        Assert.Contains("usr/bin/llcom", script, StringComparison.Ordinal);
    }

    [Fact]
    public void MacOsPackageScript_UsesHdiutilAndPkgbuildWithAppBundleIcon()
    {
        var script = ReadRepoFile("scripts/package-arc-macos.sh");

        Assert.Contains("hdiutil", script, StringComparison.Ordinal);
        Assert.Contains("pkgbuild", script, StringComparison.Ordinal);
        Assert.Contains("Contents/Info.plist", script, StringComparison.Ordinal);
        Assert.Contains("llcom.icns", script, StringComparison.Ordinal);
    }

    [Fact]
    public void LinuxPackageScript_AvoidsSharedHicolorOwnership_AndDeclaresSystemDependencies()
    {
        var script = ReadRepoFile("scripts/package-arc-linux.sh");

        Assert.Contains("Depends: dotnet-runtime-11.0, libusb-1.0-0", script, StringComparison.Ordinal);
        Assert.Contains(
            "License:        Apache-2.0 AND LGPL-3.0-or-later AND MPL-2.0 AND MIT",
            script,
            StringComparison.Ordinal);
        Assert.DoesNotContain("License:        MIT", script, StringComparison.Ordinal);
        Assert.Contains("Requires:       libusb1", script, StringComparison.Ordinal);
        Assert.Contains("Requires:       hicolor-icon-theme", script, StringComparison.Ordinal);
        Assert.Contains("--root-owner-group", script, StringComparison.Ordinal);
        Assert.Contains("%defattr(-,root,root,-)", script, StringComparison.Ordinal);
        Assert.Contains("%{_datadir}/icons/hicolor/*/apps/llcom.png", script, StringComparison.Ordinal);

        var filesSection = script[(script.IndexOf("%files", StringComparison.Ordinal) + 1)..];
        Assert.DoesNotContain("/usr/share/icons/hicolor", filesSection, StringComparison.Ordinal);
    }

    [Fact]
    public void MacOsPackageScript_UsesLlcomAppBundle_AndThreePartShortVersion()
    {
        var script = ReadRepoFile("scripts/package-arc-macos.sh");

        Assert.Contains("APP=\"$WORK/llcom.app\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("llcom_arc_osx_arm64.app", script, StringComparison.Ordinal);
        Assert.Contains("SHORT_VERSION=", script, StringComparison.Ordinal);
        Assert.Contains("<string>$SHORT_VERSION</string>", script, StringComparison.Ordinal);
        Assert.Contains("<string>$VERSION</string>", script, StringComparison.Ordinal);
        Assert.Contains("<string>15.0</string>", script, StringComparison.Ordinal);
        Assert.DoesNotContain("<string>11.0</string>", script, StringComparison.Ordinal);
        Assert.Contains("Contents/MacOS/libusb-1.0.0.dylib", script, StringComparison.Ordinal);
        Assert.Contains("Contents/MacOS/libusb-1.0.dylib", script, StringComparison.Ordinal);
        Assert.Contains("plutil -lint", script, StringComparison.Ordinal);
        Assert.Contains("Global.AppPath", script, StringComparison.Ordinal);
        Assert.Contains("runtimes/$RID/native/libusb-1.0.dylib", script, StringComparison.Ordinal);
        Assert.Contains("ARTIFACT_RID=\"${RID//-/_}\"", script, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_${ARTIFACT_RID}.dmg", script, StringComparison.Ordinal);
        Assert.Contains("llcom_arc_${ARTIFACT_RID}.pkg", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RidMatrix_IsParameterizedAcrossPublishAndPackageScripts()
    {
        var publish = ReadRepoFile("scripts/publish-arc.sh");
        var linux = ReadRepoFile("scripts/package-arc-linux.sh");
        var macos = ReadRepoFile("scripts/package-arc-macos.sh");

        Assert.Contains("aarch64|arm64) RID=\"linux-arm64\" ;;", publish, StringComparison.Ordinal);
        Assert.Contains("linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64)", publish, StringComparison.Ordinal);

        Assert.Contains("linux-x64)  PKG_ARCH=\"amd64\"; FILE_ARCH=\"x64\" ;;", linux, StringComparison.Ordinal);
        Assert.Contains("linux-arm64) PKG_ARCH=\"arm64\"; FILE_ARCH=\"arm64\" ;;", linux, StringComparison.Ordinal);
        Assert.Contains("Architecture: $PKG_ARCH", linux, StringComparison.Ordinal);
        Assert.Contains("BuildArch:      $PKG_ARCH", linux, StringComparison.Ordinal);
        Assert.Contains("ARTIFACT=\"llcom_arc_linux_${FILE_ARCH}\"", linux, StringComparison.Ordinal);
        Assert.Contains("sync_metainfo_version", linux, StringComparison.Ordinal);

        Assert.Contains("osx-arm64|osx-x64) ;;", macos, StringComparison.Ordinal);
        Assert.Contains("RID=\"${RID:-}\"", macos, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyWindowsLibusbDlls_AreRemovedFromRepositoryAndPackaging()
    {
        var root = FindRepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "llcom.Arc/Assets/DefaultFiles/libusb-1.0-x64.dll")));
        Assert.False(File.Exists(Path.Combine(root, "llcom.Arc/Assets/DefaultFiles/libusb-1.0-x86.dll")));

        foreach (var relativePath in new[]
                 {
                     "scripts/publish-arc.sh",
                     "scripts/package-arc-linux.sh",
                     "scripts/package-arc-macos.sh",
                     "scripts/package-arc-windows.ps1",
                     "llcom.Arc/README.md",
                     "tests/llcom.Arc.Tests/PublishLayoutParityTests.cs",
                 })
        {
            Assert.DoesNotContain(
                "libusb-1.0-x64.dll",
                ReadRepoFile(relativePath),
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "libusb-1.0-x86.dll",
                ReadRepoFile(relativePath),
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("scripts/package-arc-linux.sh")]
    [InlineData("scripts/package-arc-macos.sh")]
    public void PackageScripts_ReadVersionFromCsproj_AndAreExecutable(string relativePath)
    {
        var script = ReadRepoFile(relativePath);

        Assert.Contains("<Version>", script, StringComparison.Ordinal);
        Assert.Contains("VERSION=\"${VERSION:-", script, StringComparison.Ordinal);
        Assert.DoesNotContain("VERSION=\"1.1.4.2\"", script, StringComparison.Ordinal);

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var mode = File.GetUnixFileMode(RepoPath(relativePath));
        Assert.True(mode.HasFlag(UnixFileMode.UserExecute), $"{relativePath} is not user-executable.");
        Assert.True(mode.HasFlag(UnixFileMode.GroupExecute), $"{relativePath} is not group-executable.");
        Assert.True(mode.HasFlag(UnixFileMode.OtherExecute), $"{relativePath} is not world-executable.");
    }

    [Fact]
    public void Readme_DocumentsDotNet11Prerequisite_AndPlatformPackagingDependencies()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains(".NET 11", readme, StringComparison.Ordinal);
        Assert.Contains("macOS 15", readme, StringComparison.Ordinal);
        Assert.Contains("libusb-1.0.0.dylib", readme, StringComparison.Ordinal);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", readme, StringComparison.Ordinal);
        Assert.Contains("Apache-2.0 AND LGPL-3.0-or-later AND MPL-2.0 AND MIT", readme, StringComparison.Ordinal);
        Assert.Contains("libusb-1.0-0", readme, StringComparison.Ordinal);
        Assert.Contains("libusb1", readme, StringComparison.Ordinal);
        Assert.Contains("hicolor-icon-theme", readme, StringComparison.Ordinal);
        Assert.Contains("llcom.app", readme, StringComparison.Ordinal);
        Assert.Contains("CFBundleShortVersionString", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWorkflow_PackagesAllPlatforms_AndAttachesAllSevenExtensions()
    {
        var workflow = ReadRepoFile(".github/workflows/build-arc.yml");

        Assert.Contains("scripts/package-arc-linux.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/package-arc-macos.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/package-arc-windows.ps1", workflow, StringComparison.Ordinal);
        Assert.Contains("sudo apt-get update && sudo apt-get install -y libusb-1.0-0", workflow, StringComparison.Ordinal);
        Assert.Contains("plutil -lint", workflow, StringComparison.Ordinal);
        Assert.Contains("llcom.app/Contents/MacOS/libusb-1.0.0.dylib", workflow, StringComparison.Ordinal);

        var filesMarkerIndex = workflow.IndexOf("files: |", StringComparison.Ordinal);
        Assert.True(filesMarkerIndex >= 0, "Release files should use multiline 'files: |'.");
        var releaseFiles = workflow[filesMarkerIndex..];
        foreach (var extension in new[] { "*.zip", "*.tar.gz", "*.deb", "*.rpm", "*.dmg", "*.pkg", "*.exe" })
        {
            Assert.Contains(extension, releaseFiles, StringComparison.Ordinal);
        }
    }

    private static string ExtractCsprojVersion(string csproj)
    {
        var match = System.Text.RegularExpressions.Regex.Match(csproj, @"<Version>([^<]+)</Version>");
        Assert.True(match.Success, "csproj <Version> not found.");
        return match.Groups[1].Value;
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(RepoPath(relativePath));

    private static string RepoPath(string relativePath) =>
        Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));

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
