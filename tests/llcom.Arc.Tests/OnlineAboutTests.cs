using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 在线脚本页首次加载守卫与关于页自动更新的纯逻辑测试（不访问真实网络）。
/// </summary>
public class OnlineAboutTests
{
    private const string RealFeedXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" +
        "<item>\r\n" +
        "    <version>1.1.4.2</version>\r\n" +
        "    <url>https://llcom.papapoi.com/llcom.zip</url>\r\n" +
        "    <changelog>https://llcom.papapoi.com/changelog.html</changelog>\r\n" +
        "    <mandatory mode=\"1\">true</mandatory>\r\n" +
        "</item>";

    [Fact]
    public void PageAsyncLoadGuard_InitialLoadStartsOnceAndBlocksDuplicates()
    {
        var guard = new PageAsyncLoadGuard();

        Assert.True(guard.TryStartInitial());
        Assert.True(guard.InitialStarted);
        Assert.True(guard.IsLoading);
        Assert.Equal(1, guard.Generation);
        Assert.False(guard.TryStartInitial());
        Assert.False(guard.TryStart());

        Assert.True(guard.TryFinish(1));
        Assert.False(guard.IsLoading);
        Assert.True(guard.IsCurrent(1));
        Assert.False(guard.TryFinish(1));
        Assert.False(guard.TryStartInitial());
    }

    [Fact]
    public void PageAsyncLoadGuard_CancelPendingInvalidatesInFlightCallback()
    {
        var guard = new PageAsyncLoadGuard();
        Assert.True(guard.TryStartInitial());
        var initialGeneration = guard.Generation;

        guard.CancelPending();

        Assert.False(guard.IsLoading);
        Assert.False(guard.IsCurrent(initialGeneration));
        Assert.False(guard.TryFinish(initialGeneration));

        Assert.True(guard.TryStart());
        var refreshGeneration = guard.Generation;
        Assert.True(guard.TryFinish(refreshGeneration));
        Assert.False(guard.TryFinish(refreshGeneration));
    }

    [Fact]
    public void AutoUpdateFeed_TryParse_ReadsOldUiFeedShape()
    {
        Assert.True(AutoUpdateFeed.TryParse(RealFeedXml, out var version, out var url, out var changelog));

        Assert.Equal(new Version(1, 1, 4, 2), version);
        Assert.Equal("https://llcom.papapoi.com/llcom.zip", url);
        Assert.Equal("https://llcom.papapoi.com/changelog.html", changelog);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<item><version>abc</version></item>")]
    [InlineData("<other><version>1.2.3.4</version></other>")]
    [InlineData("<!DOCTYPE item [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><item><version>&xxe;</version></item>")]
    public void AutoUpdateFeed_TryParse_RejectsInvalidOrUnsafeXml(string? xml)
    {
        Assert.False(AutoUpdateFeed.TryParse(xml, out var version, out var url, out var changelog));
        Assert.Null(version);
        Assert.Null(url);
        Assert.Null(changelog);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/llcom.zip")]
    [InlineData("/relative/path.zip")]
    public void AutoUpdateFeed_TryParse_RejectsUnsafeDownloadUrls(string unsafeUrl)
    {
        var xml = $"<item><version>9.9.9.9</version><url>{unsafeUrl}</url></item>";

        Assert.True(AutoUpdateFeed.TryParse(xml, out var version, out var url, out _));
        Assert.Equal(new Version(9, 9, 9, 9), version);
        Assert.Null(url);
    }

    [Theory]
    [InlineData("1.1.4.2", "1.0.0.0", true)]
    [InlineData("1.1.4.2", "1.1.4.2", false)]
    [InlineData("1.1.4.1", "1.1.4.2", false)]
    [InlineData("1.2.0.0", "1.1.9.9", true)]
    [InlineData("2.0.0.0", "1.1.4.2", true)]
    public void AutoUpdateFeed_IsNewer_ComparesVersions(string remote, string current, bool expected)
    {
        Assert.Equal(expected, AutoUpdateFeed.IsNewer(new Version(remote), new Version(current)));
    }

    [Fact]
    public void AutoUpdateFeed_BuildFeedUrl_UsesRealFeedWithCacheBuster()
    {
        var url = AutoUpdateFeed.BuildFeedUrl();
        Assert.StartsWith(AutoUpdateFeed.FeedUrl + "?", url, StringComparison.Ordinal);
        Assert.True(AutoUpdateFeed.TryGetSafeHttpUrl(url, out var safeUrl));
        Assert.Equal(url, safeUrl);
    }

    [Fact]
    public void OnlineScriptsPage_Build_ShowsLoadingAndExplicitFailureStatus()
    {
        var page = new OnlineScriptsPage();
        Assert.Contains(
            L("OnlineScriptLoading", "Loading online scripts..."),
            CollectText(Build(page)));

        SetField(page, "_status", "Load failed: network unreachable");
        Assert.Contains("Load failed: network unreachable", CollectText(Build(page)));
        Assert.False(GetField<PageAsyncLoadGuard>(page, "_loadGuard").InitialStarted);
    }

    [Fact]
    public void AboutPage_Build_HasAutoUpdateToggleStatusAndManualCheckButton()
    {
        var page = new AboutPage();
        var original = Global.setting.autoUpdate;
        try
        {
            Global.setting.autoUpdate = true;
            SetField(page, "_updateStatus", "New version available: 1.1.4.2");
            SetField(page, "_updateAvailable", true);
            SetField(page, "_downloadUrl", "https://llcom.papapoi.com/llcom.zip");

            var node = Build(page);
            var text = CollectText(node);
            Assert.Contains(L("AboutAutoUpdate", "Auto update"), text);
            Assert.Contains(L("AboutCheckUpdate", "Check for updates"), text);
            Assert.Contains("New version available: 1.1.4.2", text);
            // 版本提示全平台保留；下载按钮仅指向 Windows 便携包，只在 Windows 展示。
            var downloadLabel = L("AboutDownloadUpdate", "Download update");
            if (OperatingSystem.IsWindows())
            {
                Assert.Contains(downloadLabel, text);
                Assert.Contains(FindButtons(node), b => ContainsText(b, downloadLabel));
            }
            else
            {
                Assert.DoesNotContain(downloadLabel, text);
                Assert.DoesNotContain(FindButtons(node), b => ContainsText(b, downloadLabel));
            }

            var checkBox = Descendants(node).OfType<CheckBox>().Single();
            Assert.True(checkBox.DefaultIsChecked);
            InvokeCheckedChanged(checkBox, false);
            Assert.False(Global.setting.autoUpdate);
            SetField(page, "_updateStatus", "");
            Assert.Contains(L("AboutAutoUpdateDisabled", "Auto update is disabled"),
                CollectText(Build(page)));
        }
        finally
        {
            Global.setting.autoUpdate = original;
            Global.setting.Save();
        }
    }

    [Fact]
    public void AboutPage_Build_ShowsExplicitNetworkFailureWithoutCrashing()
    {
        var page = new AboutPage();
        SetField(page, "_updateStatus", "Update check failed, please check your network: timeout");
        SetField(page, "_updateAvailable", false);
        SetField(page, "_downloadUrl", null);

        var text = CollectText(Build(page));
        Assert.Contains("Update check failed, please check your network: timeout", text);
        Assert.DoesNotContain(L("AboutDownloadUpdate", "Download update"), text);
        Assert.DoesNotContain(L("AboutUpToDate", "Up to date"), text);
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(Component page)
    {
        var method = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        return (Node)method!.Invoke(page, null)!;
    }

    private static void InvokeCheckedChanged(CheckBox checkBox, bool? value)
    {
        var handler = checkBox.GetType().GetProperty("IsCheckedChanged")?.GetValue(checkBox);
        Assert.NotNull(handler);
        var invoke = handler!.GetType().GetMethod("Invoke");
        Assert.NotNull(invoke);
        invoke!.Invoke(handler, new object?[] { value });
    }

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        var children = node.GetType().GetProperty("Children")?.GetValue(node) as IEnumerable;
        if (children is null) yield break;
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
            var type = node.GetType();
            var text = type.GetProperty("Text")?.GetValue(node) as string
                       ?? type.GetProperty("Content")?.GetValue(node) as string;
            if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
        }
        return sb.ToString();
    }

    private static bool ContainsText(Node root, string text) =>
        CollectText(root).Contains(text, StringComparison.Ordinal);
}
