using System.Reflection;
using AwAUI;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 跨平台窗口布局、系统主题同步、模态 InputBox 焦点以及设置页打开目录失败的回归测试。
/// 与 ThemeServiceTests 共用 GlobalAppPath 集合，避免静态 Global.setting 并行互相干扰。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class WindowPlatformTests
{
    [Fact]
    public void ConfigureMainWindow_SetsMinSizeAndSystemTheme_AndClampsOffScreenPlacement()
    {
        var setting = Global.setting;
        var original = (setting.windowLeft, setting.windowTop, setting.windowWidth,
            setting.windowHeight, setting.theme);
        try
        {
            setting.theme = ThemeService.System;
            setting.windowLeft = 5000;
            setting.windowTop = 3000;
            setting.windowWidth = 1100;
            setting.windowHeight = 720;

            var app = new LlcomArcApp();
            var screens = new FakeScreens(new Screen("primary", new Rect(0, 0, 1920, 1080),
                new Rect(0, 0, 1920, 1040), 1.0, true));
            var backend = new FakeBackend(screens);
            var servicesField = typeof(Application).GetField(
                "_platformServices", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(servicesField);
            servicesField!.SetValue(app, new PlatformServices(() => backend, () => null!));

            var options = new WindowOptions();
            var configure = typeof(LlcomArcApp).GetMethod(
                "ConfigureMainWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
            configure.Invoke(app, new object[] { options });

            Assert.Equal(WindowStateService.MinWidth, options.MinWidth);
            Assert.Equal(WindowStateService.MinHeight, options.MinHeight);
            Assert.Equal(WindowTheme.System, options.Theme);
            Assert.Equal(WindowStartupLocation.CenterScreen, options.StartupLocation);
            Assert.Null(options.Position);
            Assert.Equal(1100, options.Size.Width);
            Assert.Equal(720, options.Size.Height);
        }
        finally
        {
            setting.windowLeft = original.windowLeft;
            setting.windowTop = original.windowTop;
            setting.windowWidth = original.windowWidth;
            setting.windowHeight = original.windowHeight;
            setting.theme = original.theme;
            ThemeService.Apply(original.theme);
        }
    }

    [Fact]
    public void FocusInputBox_FocusesInputPartAndSelectsDefaultText()
    {
        var root = new UIRoot(new TestDispatcher());
        var input = new TextBox { Text = "default-value" };
        root.Mount(input);
        root.RunFrame();

        var focus = typeof(LlcomArcApp).GetMethod("FocusInputBox", BindingFlags.Static | BindingFlags.NonPublic)!;
        focus.Invoke(null, new object[] { root });

        Assert.Equal("input", root.FocusManager.FocusedElement?.GetAttribute("part"));
        Assert.Equal("default-value", root.Input.TextInputTarget?.SelectedText);
    }

    [Fact]
    public void InputBox_AttachesThemeInOpenedHandler_AndFocusesAfterLayout()
    {
        var source = ReadRepoFile("llcom.Arc", "LlcomArcApp.cs");
        Assert.Contains("dialog.Opened += _ =>", source);
        Assert.Contains("ThemeService.ApplyToRoot(root);", source);
        Assert.Contains("root.RequestAfterLayout(", source);
        Assert.Contains("FocusInputBox(root);", source);
        Assert.Contains("Theme = ThemeService.ToWindowTheme(Tools.Global.setting.theme),", source);
        // 构造阶段 Host/Root 尚未创建，不应再在 ShowDialogAsync 之前附加主题。
        Assert.DoesNotContain("if (dialog.Host?.Root is { } root) ThemeService.ApplyToRoot(root);", source);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no file manager")]
    public void SettingsPage_ReportRevealFailure_ShowsActionablePath(string? reason)
    {
        var expectedDir = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName);
        var entriesField = typeof(DeviceState).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(entriesField);
        var report = typeof(SettingsPage).GetMethod(
            "ReportRevealFailure", BindingFlags.Static | BindingFlags.NonPublic)!;

        report.Invoke(null, new object?[] { expectedDir, reason });

        var entries = (List<string>)entriesField!.GetValue(DeviceState.Shared)!;
        var latest = entries[0];
        Assert.Contains("Open URL failed:", latest);
        Assert.Contains(expectedDir, latest);
        if (reason is not null) Assert.Contains(reason, latest);
    }

    [Fact]
    public void SettingsPage_OpenLogFolder_AwaitsRevealResult()
    {
        var source = ReadRepoFile("llcom.Arc", "Views", "SettingsPage.cs");
        Assert.Contains("var revealed = await PlatformServices.Detached.Launcher.RevealAsync(dir)", source);
        Assert.Contains("if (!revealed) ReportRevealFailure(dir, null);", source);
        Assert.Contains("ReportRevealFailure(dir, ex.Message);", source);
        Assert.DoesNotContain("_ = PlatformServices.Detached.Launcher.RevealAsync", source);
    }

    [Fact]
    public void SettingsPage_ThemeComboBox_IncludesSystemOption()
    {
        var original = Global.setting.theme;
        try
        {
            Global.setting.theme = ThemeService.System;
            var build = typeof(SettingsPage).GetMethod(
                "Build", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var node = (Node)build.Invoke(new SettingsPage(), null)!;
            var items = Walk(node).OfType<ComboBox>()
                .Select(combo => combo.ItemsSource)
                .OfType<string[]>()
                .FirstOrDefault(array => array.Contains("System"));
            Assert.NotNull(items);
            Assert.Equal(new[] { "Light", "Dark", "System" }, items);
        }
        finally
        {
            Global.setting.theme = original;
            ThemeService.Apply(original);
        }
    }

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not System.Collections.IEnumerable children)
            yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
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
        throw new FileNotFoundException(string.Join("/", parts));
    }

    private sealed class TestDispatcher : IDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
    }

    private sealed class FakeScreens(params Screen[] screens) : Screens
    {
        public override bool IsSupported => true;
        public override IReadOnlyList<Screen> All => screens;
        public override Screen Primary => screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
    }

    private sealed class FakeBackend(Screens screens) : PlatformBackend
    {
        public override string Name => "test";
        public override IDispatcher Dispatcher { get; } = new TestDispatcher();
        public override Screens Screens => screens;
        public override WindowImpl CreateWindow(WindowOptions options) => null!;
        public override void Run() { }
        public override void Exit() { }
    }
}
