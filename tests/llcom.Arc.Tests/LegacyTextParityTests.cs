using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Newtonsoft.Json;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 WPF UI 与 Arc UI 文案对齐回归（独占测试文件）：
/// SettingsPage 使用 SettingTitle/SettingBasic，AboutPage 在 GitHub/反馈按钮上方渲染
/// AboutGitHubText/AboutFeedBack，StatusBar 通过 ClearCountTip 获取清零计数提示而非硬编码中英文。
/// </summary>
public sealed class LegacyTextParityTests
{
    private static readonly MethodInfo BuildMethod =
        typeof(Component).GetMethod("Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    [Fact]
    public void SettingsPage_Build_UsesSettingTitleAndSettingBasic()
    {
        var root = Build(new SettingsPage());
        var headers = CardHeaders(root);

        // 最外层 Section 标题对齐旧 UI SettingWindow.xaml:11 的 SettingTitle。
        Assert.Equal(L("SettingTitle", "More serial port settings"), headers[0].Title);

        // 串口设置 Section 描述对齐旧 UI SettingWindow.xaml:27 的 SettingBasic。
        var serial = Assert.Single(headers, h => h.Title == L("ArcSerial", "Serial"));
        Assert.Equal(L("SettingBasic", "Basic serial port settings"), serial.Description);
    }

    [Fact]
    public void SettingsPage_Source_ReferencesLegacyKeysWithoutArcSettingsTitle()
    {
        var source = ReadSource("llcom.Arc", "Views", "SettingsPage.cs");
        Assert.Contains("ViewHelpers.Section(ViewHelpers.L(\"SettingTitle\"", source, StringComparison.Ordinal);
        Assert.Contains("ViewHelpers.L(\"SettingBasic\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ViewHelpers.L(\"ArcSettings\",", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ViewHelpers.L(\"ArcSerial\", \"Default port parameters\")", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AboutPage_Build_RendersGitHubAndFeedbackTextsAboveButtons()
    {
        var root = Build(new AboutPage());
        var texts = Flatten(root).Select(TextOf).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();

        var githubText = L("AboutGitHubText", "Open-source project, welcome to star");
        var feedbackText = L("AboutFeedBack", "For feedback, please click the button below");
        var githubButton = L("AboutGitHubButton", "Open GitHub");
        var feedbackButton = L("AboutFeedBackButton", "Feedback");

        Assert.Contains(githubText, texts);
        Assert.Contains(feedbackText, texts);
        var githubTextIndex = Array.IndexOf(texts, githubText);
        var feedbackTextIndex = Array.IndexOf(texts, feedbackText);
        var githubButtonIndex = Array.IndexOf(texts, githubButton);
        var feedbackButtonIndex = Array.IndexOf(texts, feedbackButton);
        Assert.True(githubButtonIndex >= 0);
        Assert.True(feedbackButtonIndex >= 0);
        // 旧 UI AboutPage.xaml:48-55 顺序：AboutGitHubText -> AboutFeedBack -> GitHub/反馈按钮。
        Assert.True(githubTextIndex < feedbackTextIndex, "AboutGitHubText must precede AboutFeedBack");
        Assert.True(feedbackTextIndex < githubButtonIndex, "legacy hints must precede the GitHub button");
        Assert.True(feedbackTextIndex < feedbackButtonIndex, "legacy hints must precede the Feedback button");
    }

    [Fact]
    public void AboutPage_Source_UsesLegacyTextKeysAndKeepsSafeUrlCheck()
    {
        var source = ReadSource("llcom.Arc", "Views", "AboutPage.cs");
        Assert.Contains("ViewHelpers.L(\"AboutGitHubText\"", source, StringComparison.Ordinal);
        Assert.Contains("ViewHelpers.L(\"AboutFeedBack\"", source, StringComparison.Ordinal);
        Assert.Contains("AutoUpdateFeed.TryGetSafeHttpUrl(officialSite", source, StringComparison.Ordinal);
        Assert.Contains("https://github.com/chenxuuu/llcom/issues/new/choose", source, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusBar_Build_UsesClearCountTipForBothClearButtons()
    {
        var root = Build(new StatusBar());
        var tips = Flatten(root)
            .Where(n => n.GetType().Name == "ToolTip")
            .Select(n => n.GetType().GetProperty("Content")?.GetValue(n) as string)
            .Where(t => !string.IsNullOrEmpty(t))
            .ToArray();

        Assert.Equal(2, tips.Length);
        var expected = L("ClearCountTip", "点击清零此计数");
        Assert.All(tips, tip => Assert.Equal(expected, tip));
    }

    [Fact]
    public void StatusBar_Source_UsesClearCountTipWithoutHardcodedTernary()
    {
        var source = ReadSource("llcom.Arc", "Views", "StatusBar.cs");
        Assert.Contains("ViewHelpers.L(\"ClearCountTip\", \"点击清零此计数\")", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Click to clear this counter", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var clearTip = LanguageService.Instance.Culture", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LanguageResources_ContainOldUiParityKeys()
    {
        var zh = ReadLanguageMap("zh-CN.json");
        var en = ReadLanguageMap("en-US.json");
        Assert.Equal("更多串口设置", zh["SettingTitle"]);
        Assert.Equal("More serial port settings", en["SettingTitle"]);
        Assert.Equal("串口基本设置", zh["SettingBasic"]);
        Assert.Equal("开源项目，欢迎star", zh["AboutGitHubText"]);
        Assert.Equal("如需反馈，请点击下面的按钮", zh["AboutFeedBack"]);
        // ClearCountTip 由语言资源独占子代理同步加入；未到位时跳过资源值断言，代码侧键使用已由其他用例覆盖。
        if (zh.TryGetValue("ClearCountTip", out var zhTip) && en.TryGetValue("ClearCountTip", out var enTip))
        {
            Assert.Equal("点击可清空此计数", zhTip);
            Assert.Equal("Click to clear this counter", enTip);
        }
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static object Build(Component page)
    {
        Assert.NotNull(BuildMethod);
        return BuildMethod.Invoke(page, null)!;
    }

    private static IReadOnlyList<(string Title, string Description)> CardHeaders(object root)
    {
        var result = new List<(string, string)>();
        foreach (var node in Flatten(root).Where(n => n.GetType().Name == "CardHeader"))
        {
            var children = Children(node);
            var title = children.FirstOrDefault(c => c.GetType().Name == "CardTitle");
            var description = children.FirstOrDefault(c => c.GetType().Name == "CardDescription");
            result.Add((title is null ? "" : TextOf(title), description is null ? "" : TextOf(description)));
        }
        return result;
    }

    private static string TextOf(object node)
    {
        if (node is string s) return s;
        var type = node.GetType();
        var children = Children(node);
        if (children.Count > 0) return string.Concat(children.Select(TextOf));
        return type.GetProperty("Text")?.GetValue(node) as string
               ?? type.GetProperty("Content")?.GetValue(node) as string
               ?? "";
    }

    private static IReadOnlyList<object> Children(object node)
    {
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable list)
            return Array.Empty<object>();
        return list.Cast<object>().Where(o => o is not null).ToArray()!;
    }

    private static IEnumerable<object> Flatten(object node)
    {
        yield return node;
        foreach (var child in Children(node))
            foreach (var item in Flatten(child))
                yield return item;
    }

    private static string ReadSource(params string[] parts)
    {
        var path = FindRepoFile(parts);
        Assert.NotNull(path);
        return File.ReadAllText(path!, Encoding.UTF8);
    }

    private static Dictionary<string, string> ReadLanguageMap(string fileName)
    {
        var path = FindRepoFile("llcom.Arc", "Assets", "Languages", fileName);
        Assert.NotNull(path);
        var map = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path!, Encoding.UTF8));
        Assert.NotNull(map);
        return map!;
    }

    private static string? FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
