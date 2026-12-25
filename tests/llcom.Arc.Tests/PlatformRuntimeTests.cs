using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 三平台运行时行为修复回归：Lua 编解码对称、Windows 日志共享冲突、单实例陈旧 lock
/// 删除失败反馈、ConvertPage 剪贴板异步结果检查、AboutPage 下载按钮平台门控。
/// 功能测试与源码断言结合：Unix 上 FileShare 为建议锁，需用源码断言守住 Windows 共享语义。
/// </summary>
public sealed class PlatformRuntimeTests
{
    private static string ReadSource(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate, Encoding.UTF8);
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"source file not found: {string.Join('/', parts)}");
    }

    private static Encoding ExpectedLuaAnsiEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (!OperatingSystem.IsWindows()) return Encoding.UTF8;
        try { return CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.GetEncoding("GB18030"); }
        catch (Exception) { return Encoding.GetEncoding("GB18030"); }
    }

    [Fact]
    public void LuaApis_DecodeAndEncodeShareSamePlatformEncoding()
    {
        const string sample = "中文 head.lua:123 sys.lua:280";
        var expected = ExpectedLuaAnsiEncoding();
        var method = typeof(LuaApis).GetMethod("GetLuaAnsiEncoding",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        Assert.Equal(expected.CodePage, ((Encoding)method!.Invoke(null, null)!).CodePage);

        Assert.Equal(
            BitConverter.ToString(expected.GetBytes(sample)).Replace("-", ""),
            LuaApis.Utf8ToAsciiHex(sample));
        Assert.Equal(Encoding.UTF8.GetBytes(sample), LuaApis.Ascii2Utf8(expected.GetBytes(sample)));

        if (!OperatingSystem.IsWindows())
        {
            // Unix 上 head.lua:123 / sys.lua:280 的 UTF-8 错误信息必须原样往返，不能变成 GB18030 乱码。
            Assert.Equal(sample, Encoding.UTF8.GetString(LuaApis.Ascii2Utf8(Encoding.UTF8.GetBytes(sample))));
            Assert.DoesNotContain("\uFFFD", Encoding.UTF8.GetString(LuaApis.Ascii2Utf8(Encoding.UTF8.GetBytes(sample))), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Logger_And_LogReader_ShareReadWriteAndRotationLock()
    {
        var loggerSource = ReadSource("llcom.Arc", "Tools", "Logger.cs");
        var readerSource = ReadSource("llcom.Arc", "Services", "LogReader.cs");

        Assert.DoesNotContain("File.AppendAllText", loggerSource, StringComparison.Ordinal);
        Assert.DoesNotContain("File.WriteAllText", loggerSource, StringComparison.Ordinal);
        Assert.Contains("FileShare.ReadWrite", loggerSource, StringComparison.Ordinal);
        Assert.DoesNotContain("File.ReadAllLines", readerSource, StringComparison.Ordinal);
        Assert.Contains("FileShare.ReadWrite", readerSource, StringComparison.Ordinal);
        Assert.Contains("Logger.GetLogSyncRoot", readerSource, StringComparison.Ordinal);

        // 外部以 FileShare.ReadWrite 持有活跃日志文件时，Logger 追加与 LogReader 读取都不应失败。
        var logPath = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName, "uart.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var marker = $"ARC-SHARE-{Guid.NewGuid():N}";
        using (var external = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Logger.AddUartLogInfo(marker);
            var lines = LogReader.ReadTail(logPath, 50, marker);
            Assert.Contains(marker, string.Join(Environment.NewLine, lines), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Global_StaleLockDeleteFailure_ReturnsFalseWithProfileHint()
    {
        var source = ReadSource("llcom.Arc", "Tools", "Global.cs");
        Assert.DoesNotContain("catch { return true; }", source, StringComparison.Ordinal);
        var deleteIndex = source.IndexOf("File.Delete(lockPath);", StringComparison.Ordinal);
        Assert.True(deleteIndex > 0);
        var afterDelete = source[deleteIndex..];
        Assert.Contains("return false;", afterDelete, StringComparison.Ordinal);
        Assert.Contains("ProfilePathEnvironmentVariable", afterDelete, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertPage_Copy_ReusesClipboardFallbackPattern()
    {
        var source = ReadSource("llcom.Arc", "Views", "ConvertPage.cs");
        Assert.Contains("ClipboardCopyHelper.CopyResult", source, StringComparison.Ordinal);
        Assert.Contains("ShowClipboardFallback", source, StringComparison.Ordinal);
        Assert.Contains("IsSupported", source, StringComparison.Ordinal);
        Assert.Contains("SetTextAsync", source, StringComparison.Ordinal);
        Assert.Contains("ArcClipboardUnavailable", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Platform.Clipboard.SetTextAsync(_output);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AboutPage_DownloadUpdateButton_IsWindowsOnlyWhileVersionHintStaysGlobal()
    {
        var page = new AboutPage();
        SetField(page, "_updateAvailable", true);
        SetField(page, "_downloadUrl", "https://llcom.papapoi.com/llcom.zip");
        SetField(page, "_updateStatus", "New version available: 9.9.9.9");

        var root = Build(page);
        var text = CollectText(root);
        Assert.Contains("New version available: 9.9.9.9", text, StringComparison.Ordinal);
        var downloadLabel = LanguageService.Instance.T("AboutDownloadUpdate", "Download update");
        var hasDownloadButton = FindButtons(root).Any(b => CollectText(b).Contains(downloadLabel, StringComparison.Ordinal));
        Assert.Equal(OperatingSystem.IsWindows(), hasDownloadButton);

        var source = ReadSource("llcom.Arc", "Views", "AboutPage.cs");
        Assert.Contains("OperatingSystem.IsWindows()", source, StringComparison.Ordinal);
    }

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static Node Build(Component page) =>
        (Node)typeof(Component).GetMethod("Build",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(page, null)!;

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children) yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Descendants(childNode))
                    yield return descendant;
    }

    private static IEnumerable<AwA.Arc.Button> FindButtons(Node root) =>
        Descendants(root).OfType<AwA.Arc.Button>();

    private static string CollectText(Node root)
    {
        var sb = new StringBuilder();
        foreach (var node in Descendants(root))
        {
            var text = node.GetType().GetProperty("Text")?.GetValue(node) as string;
            if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
        }
        return sb.ToString();
    }
}
