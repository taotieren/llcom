using System.Reflection;
using System.Text.RegularExpressions;
using AwA.Arc;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 亮/暗主题配色回归守卫：以低成本源码文本扫描防止视图重新引入只适用于亮色的
/// 硬编码前景色/回退色，并以反射核对实际生成的样式确实使用 Arc 语义令牌。
/// 对齐旧 UI DataShowPage.xaml / MainWindow.xaml 的方向色、RawTitle 与终端获焦绿框语义。
/// </summary>
public sealed class ThemeAwareColorsTests
{
    // 旧版亮色专用硬编码色：暗色背景下对比度不足或完全不可见。
    private static readonly string[] LegacyLightOnlyColors =
    {
        "#000000", "#c62828", "#1b7f3a", "#009400", "#b45309", "#dc2626",
    };

    private static string ReadViewSource(string fileName)
    {
        var path = FindRepoFile("llcom.Arc", "Views", fileName);
        Assert.NotNull(path);
        return File.ReadAllText(path!);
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

    [Theory]
    [InlineData("DataPage.cs")]
    [InlineData("QuickSendPage.cs")]
    [InlineData("OnlineScriptsPage.cs")]
    public void Views_NoLegacyLightOnlyHardcodedColors(string fileName)
    {
        // 静态守卫：注释与样式一起扫描，避免亮色硬编码值随后续改动回流。
        var source = ReadViewSource(fileName);
        foreach (var color in LegacyLightOnlyColors)
            Assert.DoesNotContain(color, source, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("QuickSendPage.cs")]
    [InlineData("OnlineScriptsPage.cs")]
    public void Views_NoLightOnlyFallbackColorsInArcTokens(string fileName)
    {
        var source = ReadViewSource(fileName);
        Assert.DoesNotMatch(new Regex(@"var\(--arc-(warning|danger)\s*,"), source);
        Assert.Contains("var(--arc-warning)", source);
        if (fileName == "QuickSendPage.cs")
            Assert.Contains("var(--arc-danger)", source);
    }

    [Fact]
    public void DataPage_DirectionAndRawTitle_UseArcSemanticTokens()
    {
        var source = ReadViewSource("DataPage.cs");
        Assert.Contains("entry.Send ? \"var(--arc-danger)\" : \"var(--arc-success)\"", source);
        Assert.Contains("font-weight:700; color:var(--arc-foreground);", source);
        Assert.Contains("focused && Global.setting.terminal ? \"var(--arc-success)\"", source);
    }

    [Fact]
    public void DataPage_ApplyTerminalFocus_SetsArcSuccessTokenBorder()
    {
        // 反射验证真实运行时样式，而不只是源码文本。
        var method = typeof(DataPage).GetMethod("ApplyTerminalFocus", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var host = new Div();
        var element = (Element)typeof(Div)
            .GetMethod("CreateElement", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host, null)!;
        var focus = new FocusEvent("focus", false);
        typeof(Event).GetProperty("CurrentTarget", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .SetValue(focus, element);

        var terminal = Global.setting.terminal;
        try
        {
            Global.setting.terminal = true;
            method!.Invoke(null, new object[] { focus, true });
            Assert.Equal("var(--arc-success)", element.GetStyleOverride("border-color"));

            method.Invoke(null, new object[] { focus, false });
            Assert.Equal("var(--arc-border)", element.GetStyleOverride("border-color"));

            Global.setting.terminal = false;
            method.Invoke(null, new object[] { focus, true });
            Assert.Equal("var(--arc-border)", element.GetStyleOverride("border-color"));
        }
        finally
        {
            Global.setting.terminal = terminal;
        }
    }

    [Fact]
    public void PlotPage_ThemeStyles_DefaultFollowsArcAndOverridesIncludeBackground()
    {
        var field = typeof(PlotPage).GetField("ThemeStyles", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var styles = Assert.IsAssignableFrom<string[]>(field!.GetValue(null));
        Assert.Equal(4, styles.Length);
        // index 0 为空覆盖：默认绘图主题完全跟随当前 Arc 亮/暗令牌。
        Assert.Equal("", styles[0]);

        // 旧 UI PlotPage.xaml.cs:99-106 的 4 套绘图主题保留；局部覆盖必须同步覆盖
        // --arc-background，避免图表容器背景与覆盖后的前景色在亮/暗切换后错配。
        foreach (var style in styles.Skip(1))
        {
            foreach (var token in new[]
            {
                "--arc-background", "--arc-surface", "--arc-surface-raised",
                "--arc-foreground", "--arc-border", "--arc-text-secondary", "--arc-text-muted",
            })
                Assert.Contains(token + ":", style);

            var background = ExtractTokenValue(style, "--arc-background");
            var surface = ExtractTokenValue(style, "--arc-surface");
            Assert.Equal(surface, background);
        }

        var data = PlotRenderService.Build(new[] { new LinePlotPoint { N = 1, Line = 0 } });
        Assert.Null(PlotPage.CreateChart(data, "Curve", "Lua line plot points", 0).Rest?["style"]);
        for (var index = 1; index < 4; index++)
        {
            var chart = PlotPage.CreateChart(data, "Curve", "Lua line plot points", index);
            Assert.Contains("--arc-background:", chart.Rest?["style"]?.ToString() ?? "");
        }
    }

    [Fact]
    public void SettingsPage_ExposesSystemTheme_AndAwaitsRevealResult()
    {
        var source = ReadViewSource("SettingsPage.cs");
        Assert.Contains("ViewHelpers.L(\"ArcThemeSystem\", \"System\")", source);
        Assert.Contains("ThemeService.System", source);
        Assert.Contains("ThemeService.Configured", source);
        // 不允许忽略 RevealAsync 的 Task<bool> 结果。
        Assert.DoesNotContain("_ = PlatformServices.Detached.Launcher.RevealAsync", source);
        Assert.Contains("await PlatformServices.Detached.Launcher.RevealAsync(dir)", source);
        Assert.Contains("ArcStatusOpenUrlFailed", source);
        Assert.Contains("DeviceState.Shared.Add", source);
    }

    private static string ExtractTokenValue(string style, string token)
    {
        var match = Regex.Match(style, Regex.Escape(token) + @":\s*([^;]+)");
        Assert.True(match.Success, $"missing token {token} in style: {style}");
        return match.Groups[1].Value.Trim();
    }
}
