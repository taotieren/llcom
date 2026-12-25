using System.Reflection;
using System.Runtime.InteropServices;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 USB 原生库故障诊断与 --check 真实探针：
/// - 不依赖真实硬件或 libusb 缺失环境，用异常链覆盖平台安装/权限提示；
/// - 校验 --check 确实触发原生库加载并在失败时返回非零；
/// - 校验平台诊断辅助字段不改变 RuntimeDescription 既有格式。
/// </summary>
public class UsbCheckTests
{
    [Theory]
    [InlineData("Linux", "sudo apt install libusb-1.0-0", "sudo pacman -S libusb", "libusb-1.0.so.0")]
    [InlineData("macOS", "brew install libusb", "libusb-1.0.0.dylib", "libusb-1.0.0.dylib")]
    [InlineData("Windows", "libusb-1.0.dll", "libusb-1.0.dll", "libusb-1.0.dll")]
    public void DescribeUsbFailure_DllNotFound_KeepsDetailAndAddsPlatformHint(
        string platform, string expectedOne, string expectedTwo, string expectedThree)
    {
        var ex = new DllNotFoundException("Unable to load shared library 'libusb-1.0.so.0'");
        var message = UsbChannel.DescribeUsbFailure(ex, platform);

        Assert.Contains("DllNotFoundException: Unable to load shared library 'libusb-1.0.so.0'", message);
        Assert.Contains(expectedOne, message);
        Assert.Contains(expectedTwo, message);
        Assert.Contains(expectedThree, message);
    }

    [Fact]
    public void DescribeUsbFailure_TypeInitializationExceptionWithInner_KeepsChainAndHint()
    {
        var inner = new DllNotFoundException("Unable to load libusb-1.0.0.dylib");
        var ex = new TypeInitializationException("LibUsbDotNet.NativeMethods", inner);

        var message = UsbChannel.DescribeUsbFailure(ex, "macOS");

        Assert.Contains("TypeInitializationException", message);
        Assert.Contains("DllNotFoundException: Unable to load libusb-1.0.0.dylib", message);
        Assert.Contains("brew install libusb", message);
    }

    [Theory]
    [InlineData("LIBUSB_ERROR_ACCESS")]
    [InlineData("USB access denied")]
    [InlineData("Permission denied")]
    public void DescribeUsbFailure_AccessDenied_AddsLinuxUdevAndGroupHint(string detail)
    {
        var ex = new InvalidOperationException(detail);
        var message = UsbChannel.DescribeUsbFailure(ex, "Linux");

        Assert.Contains($"InvalidOperationException: {detail}", message);
        Assert.Contains("TAG+=\"uaccess\"", message);
        Assert.Contains("group", message);
    }

    [Fact]
    public void DescribeUsbFailure_UnrelatedException_KeepsOriginalDetailWithoutInstallHint()
    {
        var message = UsbChannel.DescribeUsbFailure(new InvalidOperationException("device disappeared"), "Linux");

        Assert.Equal("InvalidOperationException: device disappeared", message);
        Assert.DoesNotContain("sudo apt install", message);
    }

    [Fact]
    public void ProbeNativeLibrary_ReportsStructuredStatus()
    {
        var probe = UsbChannel.ProbeNativeLibrary();

        Assert.NotNull(probe.Diagnostic);
        Assert.False(string.IsNullOrWhiteSpace(probe.Diagnostic));
        if (probe.Ok)
        {
            Assert.True(probe.DeviceCount >= 0);
            Assert.Equal($"Found {probe.DeviceCount} device(s)", probe.Status);
        }
        else
        {
            Assert.Equal(0, probe.DeviceCount);
            Assert.StartsWith("USB unavailable: ", probe.Status, StringComparison.Ordinal);
            Assert.Contains(probe.Diagnostic, probe.Status, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ProgramCheck_RunsNativeProbe_AndFailsOnUsbUnavailable()
    {
        var program = ReadRepoFile("llcom.Arc", "Program.cs");
        var usbChannel = ReadRepoFile("llcom.Arc", "Services", "UsbChannel.cs");

        Assert.Contains("USB channel:", program, StringComparison.Ordinal);
        Assert.Contains("UsbChannel.ProbeNativeLibrary()", program, StringComparison.Ordinal);
        Assert.Contains("LLCOM --check failed:", program, StringComparison.Ordinal);
        Assert.Contains("return failed ? 1 : 0;", program, StringComparison.Ordinal);
        Assert.Contains("new UsbContext()", usbChannel, StringComparison.Ordinal);

        // LibUsbDotNet 3.0.102-alpha 已注册 DllImportResolver，llcom.Arc 不得重复注册。
        Assert.DoesNotContain("SetDllImportResolver", program, StringComparison.Ordinal);
        Assert.DoesNotContain("SetDllImportResolver", usbChannel, StringComparison.Ordinal);
    }

    [Fact]
    public void PlatformInfo_CheckDiagnostics_KeepsRuntimeDescriptionFormatAndAddsDetails()
    {
        Assert.Equal(
            $"{RuntimeInformation.FrameworkDescription} / {PlatformInfo.Architecture} / {PlatformInfo.Current}",
            PlatformInfo.RuntimeDescription);

        var diagnostics = PlatformInfo.CheckDiagnostics();
        var informationalVersion = typeof(PlatformInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        Assert.Contains($"AssemblyInformationalVersion: {informationalVersion}", diagnostics, StringComparison.Ordinal);
        Assert.Contains($"OS: {RuntimeInformation.OSDescription}", diagnostics, StringComparison.Ordinal);
        Assert.Contains($"RID: {RuntimeInformation.RuntimeIdentifier}", diagnostics, StringComparison.Ordinal);
        Assert.Contains($"AppPath: {PlatformInfo.AppPath} (writable: {PlatformInfo.IsAppPathWritable})", diagnostics, StringComparison.Ordinal);
        Assert.Contains($"ProfilePath: {PlatformInfo.ProfilePath} (writable: {PlatformInfo.IsProfilePathWritable})", diagnostics, StringComparison.Ordinal);
        Assert.Contains("DOTNET_BUNDLE_EXTRACT_BASE_DIR: ", diagnostics, StringComparison.Ordinal);
        Assert.Equal(Global.AppPath, PlatformInfo.AppPath);
        Assert.Equal(Global.ProfilePath, PlatformInfo.ProfilePath);
    }

    [Fact]
    public void PlatformInfo_EnvironmentOverrides_AreReflected()
    {
        const string bundleVariable = "DOTNET_BUNDLE_EXTRACT_BASE_DIR";
        var savedBundle = Environment.GetEnvironmentVariable(bundleVariable);
        var savedProfile = Environment.GetEnvironmentVariable(ProfilePathResolver.ProfilePathEnvironmentVariable);
        var temp = Path.Combine(Path.GetTempPath(), $"llcom-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            Environment.SetEnvironmentVariable(bundleVariable, temp);
            Environment.SetEnvironmentVariable(ProfilePathResolver.ProfilePathEnvironmentVariable, temp);

            Assert.Equal(temp, PlatformInfo.BundleExtractDirectory);
            Assert.True(PlatformInfo.HasBundleExtractDirectoryOverride);
            Assert.Equal(temp + Path.DirectorySeparatorChar, PlatformInfo.ProfilePath);
            Assert.True(PlatformInfo.IsProfilePathWritable);
            Assert.Contains("DOTNET_BUNDLE_EXTRACT_BASE_DIR: " + temp + " (env)", PlatformInfo.CheckDiagnostics(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(bundleVariable, savedBundle);
            Environment.SetEnvironmentVariable(ProfilePathResolver.ProfilePathEnvironmentVariable, savedProfile);
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Repo file not found: " + Path.Combine(parts));
    }
}
