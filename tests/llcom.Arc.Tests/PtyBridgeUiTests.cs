using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Newtonsoft.Json;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// PTY 桥接 UI 接入、生命周期、语言资源与文档的低成本回归测试。
/// 通过反射驱动真实 Build()，不启动真实 PTY 或真实串口，避免测试副作用。
/// </summary>
public sealed class PtyBridgeUiTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly string[] RequiredPtyBridgeKeys =
    {
        "ArcPtyBridgeSection", "ArcPtyBridgeDesc", "ArcPtyBridgeRealPort",
        "ArcPtyBridgeStart", "ArcPtyBridgeStop", "ArcPtyBridgeSlavePath",
        "ArcPtyBridgeCopyPath", "ArcPtyBridgeRunning", "ArcPtyBridgeIdle",
        "ArcPtyBridgeUnsupported", "ArcPtyBridgeNoPtyDevice",
        "ArcPtyBridgeCounters", "ArcPtyBridgeError", "ArcPtyBridgeParams",
        "ArcPtyBridgePortBusy",
    };

    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public void Dispose()
    {
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void SerialMonitorPage_LinuxMacOs_ShowsRealPtyBridgeControls(string culture)
    {
        if (!PtyBridgeService.IsPlatformSupported) return;

        LanguageService.Instance.Load(culture);
        var root = Build(new SerialMonitorPage());
        var expectedPorts = new SerialPortCatalog().ListPorts();

        var section = Walk(root).OfType<Card>()
            .FirstOrDefault(c => TextOf(c).Contains(L("ArcPtyBridgeSection", "PTY bridge"), StringComparison.Ordinal));
        Assert.NotNull(section);
        var sectionText = TextOf(section!);
        Assert.Contains(L("ArcPtyBridgeDesc", "Bridge a real serial port"), sectionText, StringComparison.Ordinal);
        Assert.DoesNotContain(L("ArcPtyBridgeUnsupported", "PTY bridge requires Linux"), sectionText, StringComparison.Ordinal);
        Assert.Contains(L("ArcPtyBridgeRealPort", "Real serial port"), sectionText, StringComparison.Ordinal);
        Assert.Contains(TemplatePrefix("ArcPtyBridgeParams", "Serial parameters (from main settings): "),
            sectionText, StringComparison.Ordinal);
        Assert.Contains(L("ArcPtyBridgeSlavePath", "PTY slave path: "), sectionText, StringComparison.Ordinal);
        Assert.Contains(TemplatePrefix("ArcPtyBridgeCounters", "Target → device: "),
            sectionText, StringComparison.Ordinal);
        Assert.Contains(new[]
        {
            L("ArcPtyBridgeIdle", "PTY bridge idle"),
            L("ArcPtyBridgeRunning", "PTY bridge running: "),
            L("ArcPtyBridgeError", "PTY bridge error: "),
        }, s => sectionText.Contains(s, StringComparison.Ordinal));

        var combos = Walk(section!).OfType<ComboBox>().ToList();
        var portCombo = Assert.Single(combos);
        var items = (portCombo.ItemsSource as IEnumerable)?.Cast<object>().ToArray() ?? Array.Empty<object>();
        Assert.Equal(expectedPorts.Count, items.Length);
        for (var i = 0; i < expectedPorts.Count; i++)
            Assert.Equal(expectedPorts[i], items[i]?.ToString());
        Assert.Equal(expectedPorts.Count > 0, !Prop<bool>(portCombo, "Disabled"));
        if (expectedPorts.Count == 0)
            Assert.Contains(L("ArcNoSerialPort", "No serial port"), sectionText, StringComparison.Ordinal);

        var buttons = Walk(section!).OfType<ArcButton>().ToList();
        var start = Assert.Single(buttons, b => TextOf(b) == L("ArcPtyBridgeStart", "Start PTY bridge"));
        Assert.Single(buttons, b => TextOf(b) == L("ArcPtyBridgeStop", "Stop PTY bridge"));
        Assert.Single(buttons, b => TextOf(b) == L("ArcPtyBridgeCopyPath", "Copy path"));

        var nativePty = PtyBridgeService.IsNativePtyAvailable;
        Assert.Equal(nativePty && expectedPorts.Count > 0, !Prop<bool>(start, "Disabled"));
        if (nativePty)
            Assert.DoesNotContain(L("ArcPtyBridgeNoPtyDevice", "No native PTY device"), sectionText, StringComparison.Ordinal);
        else
            Assert.Contains(L("ArcPtyBridgeNoPtyDevice", "No native PTY device"), sectionText, StringComparison.Ordinal);
    }

    [Fact]
    public void SerialMonitorPage_WindowsBranch_ShowsOnlyUnsupportedNoticeWithoutStartButton()
    {
        var pageSource = ReadRepoFile("llcom.Arc/Views/SerialMonitorPage.cs");
        var guard = pageSource.IndexOf("if (!PtyBridgeService.IsPlatformSupported)", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        var linuxBranch = pageSource.IndexOf("var nativePty = PtyBridgeService.IsNativePtyAvailable;", guard, StringComparison.Ordinal);
        Assert.True(linuxBranch > guard);
        var windowsBranch = pageSource[guard..linuxBranch];
        Assert.Contains("ArcPtyBridgeUnsupported", windowsBranch, StringComparison.Ordinal);
        Assert.Contains("ArcPtyBridgeSection", windowsBranch, StringComparison.Ordinal);
        Assert.DoesNotContain("ArcPtyBridgeStart", windowsBranch, StringComparison.Ordinal);
        Assert.DoesNotContain("PtyBridgeService.Shared.Start", windowsBranch, StringComparison.Ordinal);

        if (OperatingSystem.IsWindows())
        {
            LanguageService.Instance.Load("zh-CN");
            var root = Build(new SerialMonitorPage());
            var section = Walk(root).OfType<Card>()
                .First(c => TextOf(c).Contains(L("ArcPtyBridgeSection", "PTY bridge"), StringComparison.Ordinal));
            Assert.Contains(L("ArcPtyBridgeUnsupported", "PTY bridge requires Linux"), TextOf(section), StringComparison.Ordinal);
            Assert.DoesNotContain(Walk(section).OfType<ArcButton>(),
                b => TextOf(b) == L("ArcPtyBridgeStart", "Start PTY bridge"));
        }
    }

    [Fact]
    public void SerialMonitorPage_MountUnmount_SubscribesPtyBridgeStatusChanged()
    {
        var eventField = typeof(PtyBridgeService).GetField("StatusChanged",
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(eventField);

        var target = eventField!.IsStatic ? null : PtyBridgeService.Shared;
        var before = CountListeners(eventField.GetValue(target) as Delegate);
        var page = new SerialMonitorPage();
        var mount = typeof(Component).GetMethod("OnMount", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var unmount = typeof(Component).GetMethod("OnUnmount", BindingFlags.Instance | BindingFlags.NonPublic)!;

        try
        {
            mount.Invoke(page, null);
            Assert.Equal(before + 1, CountListeners(eventField.GetValue(target) as Delegate));
        }
        finally
        {
            unmount.Invoke(page, null);
        }

        Assert.Equal(before, CountListeners(eventField.GetValue(target) as Delegate));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void LanguageResources_ContainAllPtyBridgeKeysWithNonEmptyValues(string culture)
    {
        var map = ReadLanguageMap(culture);
        foreach (var key in RequiredPtyBridgeKeys)
        {
            Assert.True(map.TryGetValue(key, out var value), $"Missing PTY bridge language key '{key}' in {culture}");
            Assert.False(string.IsNullOrWhiteSpace(value), $"Empty PTY bridge language key '{key}' in {culture}");
        }
    }

    [Fact]
    public void SerialMonitorPage_RemovedNoOpRefreshButton()
    {
        var pageSource = ReadRepoFile("llcom.Arc/Views/SerialMonitorPage.cs");
        Assert.DoesNotContain("SerialMonitorRefresh", pageSource, StringComparison.Ordinal);
        Assert.DoesNotContain("() => { }", pageSource, StringComparison.Ordinal);

        LanguageService.Instance.Load("zh-CN");
        var root = Build(new SerialMonitorPage());
        var refreshLabel = L("SerialMonitorRefresh", "Refresh process and serial list");
        Assert.DoesNotContain(Walk(root).OfType<ArcButton>(), b => TextOf(b) == refreshLabel);
    }

    [Fact]
    public void Readme_DocumentsPtyBridgeReplacementAndSerialGroupRequirement()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");
        Assert.Contains("### Linux/macOS PTY 桥接（替代旧版串口监听）", readme, StringComparison.Ordinal);
        Assert.Contains("serial_monitor.dll", readme, StringComparison.Ordinal);
        Assert.Contains("/dev/pts/N", readme, StringComparison.Ordinal);
        Assert.Contains("uucp", readme, StringComparison.Ordinal);
        Assert.Contains("dialout", readme, StringComparison.Ordinal);
        Assert.Contains("无需 root", readme, StringComparison.Ordinal);
        Assert.Contains("关闭主串口页连接", readme, StringComparison.Ordinal);
        Assert.Contains("Windows 仍显示旧版监听能力状态", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void LlcomArcApp_OnExit_StopsPtyBridgeBeforeBaseExit()
    {
        var appSource = ReadRepoFile("llcom.Arc/LlcomArcApp.cs");
        var exitStart = appSource.IndexOf("OnExit(int exitCode)", StringComparison.Ordinal);
        Assert.True(exitStart >= 0);
        var exit = appSource[exitStart..];
        var stop = exit.IndexOf("PtyBridgeService.Shared.Stop();", StringComparison.Ordinal);
        var baseExit = exit.IndexOf("base.OnExit(exitCode);", StringComparison.Ordinal);
        Assert.True(stop >= 0 && baseExit > stop);
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static string TemplatePrefix(string key, string fallback)
    {
        var value = L(key, fallback);
        var index = value.IndexOf("{0", StringComparison.Ordinal);
        return index >= 0 ? value[..index] : value;
    }

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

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
            else if (child is IEnumerable nested && child is not string)
            {
                foreach (var item in nested)
                {
                    if (item is Node nestedNode)
                    {
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                    }
                }
            }
        }
    }

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n =>
            n.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? ""));

    private static T Prop<T>(object obj, string name) where T : struct
    {
        var value = obj.GetType()
            .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj);
        return value is T typed ? typed : default;
    }

    private static int CountListeners(Delegate? d) => d?.GetInvocationList().Length ?? 0;

    private static Dictionary<string, string> ReadLanguageMap(string culture)
    {
        var json = ReadRepoFile($"llcom.Arc/Assets/Languages/{culture}.json");
        return JsonConvert.DeserializeObject<Dictionary<string, string>>(json)
            ?? throw new InvalidOperationException($"Cannot parse language file: {culture}");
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
