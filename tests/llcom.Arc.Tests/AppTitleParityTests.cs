using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Newtonsoft.Json;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 UI 品牌/标题对齐回归测试：窗口标题与主页面头部统一使用旧版 AppTitle/AboutSubTitle，
/// 语言资源补齐 AppTitle/ClearCountTip 并修正 LuaFileName 冒号，程序集元数据对齐旧版 AssemblyInfo。
/// 全部脱离 GUI 运行，语言切换测试在 finally 中还原原语言。
/// </summary>
[Collection("LeftWorkspaceUi")]
public sealed class AppTitleParityTests : IDisposable
{
    private const string AppTitleFallback = "LLCOM - Debug serial port with Lua!";
    private const string AboutSubTitleFallback = "Debug serial port with Lua scripts";
    private const string ClearCountTipZh = "点击可清空此计数";
    private const string ClearCountTipEn = "Click to clear this counter";

    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public void Dispose()
    {
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void LanguageResources_AppTitleAndAboutSubTitle_MatchLegacyWpfXaml(string culture)
    {
        var arc = ReadLanguageJson(culture);
        var legacy = ReadLegacyXaml(culture);

        Assert.Equal(legacy["AppTitle"], arc["AppTitle"]);
        Assert.Equal(legacy["AboutSubTitle"], arc["AboutSubTitle"]);
    }

    [Theory]
    [InlineData("zh-CN", ClearCountTipZh, "文件名：")]
    [InlineData("en-US", ClearCountTipEn, "File name:")]
    public void LanguageResources_HaveClearCountTip_AndLuaFileNameColon(
        string culture, string expectedTip, string expectedLuaFileName)
    {
        var arc = ReadLanguageJson(culture);
        var legacy = ReadLegacyXaml(culture);

        Assert.Equal(expectedTip, arc["ClearCountTip"]);
        Assert.Equal(expectedLuaFileName, arc["LuaFileName"]);
        Assert.Equal(legacy["LuaFileName"], arc["LuaFileName"]);
    }

    [Fact]
    public void AssemblyMetadata_MatchesLegacyAssemblyInfo_AndKeepsArcEntryPoints()
    {
        var assembly = typeof(LlcomArcApp).Assembly;
        Assert.Equal("能跑lua脚本的开源串口调试工具！",
            assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
        Assert.Equal("LLCOM", assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.Equal("晨旭", assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company);
        Assert.Equal("https://github.com/chenxuuu/llcom",
            assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description);
        Assert.Equal(new Version(1, 1, 4, 2), assembly.GetName().Version);

        var csproj = ReadRepoFile("llcom.Arc", "llcom.Arc.csproj");
        Assert.Contains("<AssemblyName>llcom</AssemblyName>", csproj, StringComparison.Ordinal);
        Assert.Contains("<ApplicationTitle>llcom</ApplicationTitle>", csproj, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void MainPageHeader_UsesLegacyBrandAndTitles_WithoutArcBranding(string culture)
    {
        LanguageService.Instance.Load(culture);
        var legacy = ReadLegacyXaml(culture);
        var header = FindHeader(BuildMainPage());

        var icons = Walk(header).OfType<AwAUI.UI.Icon>().ToList();
        Assert.Contains(icons, i => i.Label == "LLCOM");
        Assert.DoesNotContain(icons, i => i.Label == "llcom.Arc");

        var texts = Walk(header).OfType<TextNode>()
            .Select(n => n.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? "")
            .ToList();
        Assert.Contains(legacy["AppTitle"], texts);
        Assert.Contains(legacy["AboutSubTitle"], texts);
        Assert.DoesNotContain("ArcOverviewDesc", texts);
        Assert.DoesNotContain(texts, t => t.Contains("llcom.Arc", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texts, t => t.Contains("Cross-platform serial debugging workspace", StringComparison.Ordinal));
    }

    [Fact]
    public void ProgramErrorMessages_UseLegacyBrand_AndKeepCheckOutputFormat()
    {
        var source = ReadRepoFile("llcom.Arc", "Program.cs");
        Assert.DoesNotContain("\"llcom.Arc", source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LLCOM 已在运行", source, StringComparison.Ordinal);
        Assert.Contains("LLCOM is already running from this folder", source, StringComparison.Ordinal);
        Assert.Contains("LLCOM --check failed:", source, StringComparison.Ordinal);
        Assert.Contains("Serial ports:", source, StringComparison.Ordinal);
        Assert.Contains("Lua runtime:", source, StringComparison.Ordinal);
        Assert.Contains("Network channel:", source, StringComparison.Ordinal);
        Assert.Contains("USB channel:", source, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowTitle_UsesAppTitleAndRefreshesOnLanguageChanged()
    {
        var appSource = ReadRepoFile("llcom.Arc", "LlcomArcApp.cs");
        Assert.Contains("options.Title = ViewHelpers.L(\"AppTitle\", \"LLCOM - Debug serial port with Lua!\");",
            appSource, StringComparison.Ordinal);
        Assert.Contains("LanguageService.Instance.Changed += OnTitleLanguageChanged;",
            appSource, StringComparison.Ordinal);
        Assert.Contains("LanguageService.Instance.Changed -= OnTitleLanguageChanged;",
            appSource, StringComparison.Ordinal);
        Assert.Contains("BuildLoadErrorNotice", appSource, StringComparison.Ordinal);

        var app = new LlcomArcApp();
        var manager = new FakeWindowManager();
        app.WindowManager = manager;
        manager.MainWindow.Title = "llcom.Arc";

        var configure = typeof(LlcomArcApp).GetMethod(
            "ConfigureMainWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var options = new WindowOptions { Title = "llcom.Arc" };
        configure.Invoke(app, new object[] { options });
        Assert.Equal(LanguageService.Instance.T("AppTitle", AppTitleFallback), options.Title);

        var handler = typeof(LlcomArcApp).GetMethod(
            "OnTitleLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(handler);
        var listener = (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), app, handler!);

        try
        {
            LanguageService.Instance.Changed += listener;
            LanguageService.Instance.Load("zh-CN");
            Assert.Equal(ReadLegacyXaml("zh-CN")["AppTitle"], manager.MainWindow.Title);
            LanguageService.Instance.Load("en-US");
            Assert.Equal(ReadLegacyXaml("en-US")["AppTitle"], manager.MainWindow.Title);

            // OnExit 解绑后再次切换语言不应再改写窗口标题。
            app.OnExit(0);
            LanguageService.Instance.Load("zh-CN");
            Assert.Equal(ReadLegacyXaml("en-US")["AppTitle"], manager.MainWindow.Title);
        }
        finally
        {
            LanguageService.Instance.Changed -= listener;
        }
    }

    private static Node BuildMainPage()
    {
        var build = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        return (Node)build.Invoke(new MainPage(), null)!;
    }

    private static Node FindHeader(Node root) => Walk(root).OfType<Div>()
        .First(d => StyleOf(d).Contains("justify-content:space-between", StringComparison.Ordinal)
                    && StyleOf(d).Contains("border-bottom:1px solid var(--arc-border)", StringComparison.Ordinal));

    private static string StyleOf(Node node) =>
        node.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(node)?.ToString() ?? "";

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
        {
            if (child is Node childNode)
            {
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
            }
        }
    }

    private static Dictionary<string, string> ReadLanguageJson(string culture)
    {
        var path = FindRepoFile("llcom.Arc", "Assets", "Languages", $"{culture}.json");
        Assert.NotNull(path);
        return JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path!))!;
    }

    private static Dictionary<string, string> ReadLegacyXaml(string culture)
    {
        var text = ReadRepoFile("llcom", "languages", $"{culture}.xaml");
        var keys = new[] { "AppTitle", "AboutSubTitle", "LuaFileName" };
        return keys.ToDictionary(key => key, key =>
        {
            var match = Regex.Match(text,
                $@"<system:String x:Key=""{Regex.Escape(key)}"">([^<]*)</system:String>");
            Assert.True(match.Success, $"legacy key '{key}' not found in {culture}.xaml");
            return match.Groups[1].Value;
        }, StringComparer.Ordinal);
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var path = FindRepoFile(parts);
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

#pragma warning disable CS8609 // AwAUI 基类未标注泛型返回可空性，测试桩无需匹配其注解。
    private sealed class FakeWindowManager : WindowManager
    {
        public Window Window { get; } = new Window();
        public override bool SupportsMultipleWindows => true;
        public override Window MainWindow => Window;
        public override Window ActiveWindow => Window;
        public override IReadOnlyList<Window> Windows => new[] { Window };
        public override Window? Find(string key) => null;
        public override Window OpenOrActivate(string key, Func<Window> factory, Window? owner = null) => Window;
        public override void Show(Window window, Window? owner = null) { }
        public override Task ShowDialogAsync(Window window, Window? owner = null, CancellationToken ct = default)
            => Task.CompletedTask;
        public override Task<TResult> ShowDialogAsync<TResult>(Window window, Window? owner = null, CancellationToken ct = default)
            => Task.FromResult(default(TResult)!);
    }
#pragma warning restore CS8609
}
