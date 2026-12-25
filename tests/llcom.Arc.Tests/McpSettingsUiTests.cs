using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Newtonsoft.Json;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 独立 MCP 工具页、应用生命周期、语言资源与 README 的低成本回归测试。
/// 通过反射驱动真实 Build()，不启动真实监听，也不连接外部服务。
/// </summary>
public sealed class McpSettingsUiTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly string[] RequiredMcpKeys =
    {
        "ArcMcpToolLabel", "ArcMcpSection", "ArcMcpServer", "ArcMcpEnabled", "ArcMcpHost", "ArcMcpPort",
        "ArcMcpPortRequired", "ArcMcpRunning", "ArcMcpStopped", "ArcMcpError", "ArcMcpClient", "ArcMcpClientUrl",
        "ArcMcpClientConnect", "ArcMcpClientCall", "ArcMcpClientToolName", "ArcMcpClientArguments",
        "ArcMcpClientResult", "ArcMcpClientConnected", "ArcMcpClientFailed",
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
    public void McpPage_Build_ContainsMcpServerAndClientControls(string culture)
    {
        LanguageService.Instance.Load(culture);
        var root = Build(new McpPage());

        var allText = TextOf(root);
        Assert.Contains(L("ArcMcpSection", "MCP (HTTP)"), allText, StringComparison.Ordinal);
        foreach (var (key, fallback) in new[]
        {
            ("ArcMcpServer", "MCP server"),
            ("ArcMcpEnabled", "Enable MCP HTTP server"),
            ("ArcMcpHost", "Listen host"),
            ("ArcMcpPort", "Listen port"),
            ("ArcMcpClient", "MCP client"),
            ("ArcMcpClientUrl", "Server endpoint URL"),
            ("ArcMcpClientConnect", "Connect & list tools"),
            ("ArcMcpClientCall", "Call tool"),
            ("ArcMcpClientToolName", "Tool name"),
            ("ArcMcpClientArguments", "Arguments (JSON)"),
            ("ArcMcpClientResult", "Result"),
        })
        {
            Assert.Contains(L(key, fallback), allText, StringComparison.Ordinal);
        }

        // 服务端状态行必须显示运行端点、端口待设置、启动失败或已停用四种之一。
        Assert.Contains(new[]
        {
            L("ArcMcpRunning", "MCP endpoint: "),
            L("ArcMcpPortRequired", "Set a listen port (1-65535) to start the MCP server"),
            L("ArcMcpStopped", "MCP server disabled"),
            L("ArcMcpError", "MCP start failed: "),
        }, s => allText.Contains(s, StringComparison.Ordinal));

        var checkBoxes = Walk(root).OfType<CheckBox>().ToList();
        Assert.Contains(checkBoxes, b => TextOf(b).Contains(L("ArcMcpEnabled", "Enable MCP HTTP server"), StringComparison.Ordinal));

        // MCP 页面至少包含监听地址/端口、客户端端点、工具名、参数与结果显示框。
        Assert.True(Walk(root).OfType<TextBox>().Count() >= 6);
        var buttons = Walk(root).OfType<ArcButton>().Select(TextOf).ToList();
        Assert.Contains(L("ArcMcpClientConnect", "Connect & list tools"), buttons);
        Assert.Contains(L("ArcMcpClientCall", "Call tool"), buttons);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void MainPage_SingleSelectsMcpPageFromSecondaryTools(string culture)
    {
        LanguageService.Instance.Load(culture);
        var label = L("ArcMcpToolLabel", "MCP");
        Assert.Equal("MCP", label);

        var page = new MainPage();
        var activateGroup = typeof(MainPage).GetMethod("ActivateGroup", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var toolGroup = typeof(MainPage).GetNestedType("ToolGroup", BindingFlags.NonPublic)!;
        activateGroup.Invoke(page, new[] { Enum.Parse(toolGroup, "Tools") });

        Node Root() => (Node)BuildMethod.Invoke(page, null)!;
        var root = Root();
        var mcpButton = Walk(root).OfType<ArcButton>().Last(b => TextOf(b) == label);
        var onClick = mcpButton.GetType()
            .GetProperty("OnClick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(mcpButton) as Delegate;
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);

        var selected = Root();
        var scroll = Assert.Single(Walk(selected).OfType<ScrollViewer>());
        var columnPage = Assert.Single(scroll.Children!.Cast<Node>().OfType<Component>(),
            c => c is not ScrollViewer);
        Assert.IsType<McpPage>(columnPage);

        var subButtons = Walk(selected).OfType<ArcButton>().Where(b => TextOf(b) == label).ToList();
        Assert.Single(subButtons);
        Assert.Equal("Primary", VariantOf(subButtons[0]));

        // 再次点击已选中的 MCP 仍保持单选显示，不会关闭页面。
        var onClickAgain = subButtons[0].GetType()
            .GetProperty("OnClick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(subButtons[0]) as Delegate;
        Assert.NotNull(onClickAgain);
        onClickAgain!.DynamicInvoke(onClickAgain.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray());
        var stillSelected = Root();
        var stillScroll = Assert.Single(Walk(stillSelected).OfType<ScrollViewer>());
        Assert.IsType<McpPage>(Assert.Single(stillScroll.Children!.Cast<Node>().OfType<Component>(),
            c => c is not ScrollViewer));
    }

    [Fact]
    public void SettingsPage_ExcludesMcpSectionAndCaptureStateFields()
    {
        var root = Build(new SettingsPage());
        Assert.DoesNotContain(L("ArcMcpSection", "MCP (HTTP)"), TextOf(root), StringComparison.Ordinal);
        Assert.DoesNotContain(L("ArcMcpEnabled", "Enable MCP HTTP server"), TextOf(root), StringComparison.Ordinal);
        Assert.DoesNotContain(Walk(root).OfType<CheckBox>(),
            b => TextOf(b).Contains(L("ArcMcpEnabled", "Enable MCP HTTP server"), StringComparison.Ordinal));

        var capture = typeof(SettingsPage).GetMethod("CaptureState",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(capture);

        var setting = Llcom.Arc.Tools.Global.setting;
        var saved = (setting.mcpEnabled, setting.mcpHost, setting.mcpPort, setting.mcpClientUrl);
        try
        {
            var before = (string)capture!.Invoke(null, null)!;
            setting.mcpEnabled = !saved.mcpEnabled;
            setting.mcpHost = "127.0.0.2";
            setting.mcpPort = 18080;
            setting.mcpClientUrl = "http://127.0.0.1:18080/mcp";
            Assert.Equal(before, (string)capture.Invoke(null, null)!);
        }
        finally
        {
            setting.mcpEnabled = saved.mcpEnabled;
            setting.mcpHost = saved.mcpHost;
            setting.mcpPort = saved.mcpPort;
            setting.mcpClientUrl = saved.mcpClientUrl;
        }
    }

    [Fact]
    public void McpPage_McpPortTextBox_RequiresExplicitValidPort()
    {
        var setting = Llcom.Arc.Tools.Global.setting;
        var settingsPath = Path.Combine(Llcom.Arc.Tools.Global.ProfilePath, "settings.json");
        var saved = (setting.mcpEnabled, setting.mcpHost, setting.mcpPort, setting.mcpClientUrl);
        var backup = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        try
        {
            setting.mcpEnabled = true;
            setting.mcpPort = McpHttpServer.UnsetPort;
            var root = Build(new McpPage());
            var boxes = Walk(root).OfType<TextBox>().ToList();
            var portBox = Assert.Single(boxes, b => b.Watermark == "1-65535");
            Assert.Equal("", portBox.Text);
            Assert.Contains(boxes, b => b.Watermark == "http://127.0.0.1:<port>/mcp");
            Assert.Contains(
                L("ArcMcpPortRequired", "Set a listen port (1-65535) to start the MCP server"),
                TextOf(root),
                StringComparison.Ordinal);

            var changed = typeof(TextBox).GetProperty("TextChanged")?.GetValue(portBox) as Action<string>;
            Assert.NotNull(changed);
            foreach (var invalid in new[] { "", "   ", "abc", "0", "-1", "65536" })
            {
                changed!(invalid);
                Assert.Equal(McpHttpServer.UnsetPort, setting.mcpPort);
            }

            changed!("8080");
            Assert.Equal(8080, setting.mcpPort);
        }
        finally
        {
            setting.mcpEnabled = saved.mcpEnabled;
            setting.mcpHost = saved.mcpHost;
            setting.mcpPort = saved.mcpPort;
            setting.mcpClientUrl = saved.mcpClientUrl;
            if (backup is null)
            {
                if (File.Exists(settingsPath)) File.Delete(settingsPath);
            }
            else File.WriteAllBytes(settingsPath, backup);
        }
    }

    [Fact]
    public void McpPage_MountUnmount_SubscribesMcpServerStateChanged()
    {
        var eventField = typeof(McpHttpServer).GetField("StateChanged",
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(eventField);

        var target = eventField!.IsStatic ? null : McpHttpServer.Shared;
        var before = CountListeners(eventField.GetValue(target) as Delegate);
        var page = new McpPage();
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

    [Fact]
    public void LlcomArcApp_Lifecycle_WiresMcpServerStartAndStop()
    {
        var appSource = ReadRepoFile("llcom.Arc/LlcomArcApp.cs");
        var initStart = appSource.IndexOf("OnFrameworkInitializationCompleted()", StringComparison.Ordinal);
        var exitStart = appSource.IndexOf("OnExit(int exitCode)", StringComparison.Ordinal);
        Assert.True(initStart >= 0 && exitStart > initStart);

        var init = appSource[initStart..exitStart];
        Assert.Contains("PublishLoadErrorIfAny();", init, StringComparison.Ordinal);
        Assert.Contains("McpHttpServer.Shared.StartIfEnabled();", init, StringComparison.Ordinal);
        Assert.Contains("Settings.Changed += OnMcpSettingsChanged;", init, StringComparison.Ordinal);
        Assert.Contains("McpHttpServer.Shared.Stop();", appSource[exitStart..], StringComparison.Ordinal);
        Assert.Contains("Settings.Changed -= OnMcpSettingsChanged;", appSource[exitStart..], StringComparison.Ordinal);

        var handler = typeof(LlcomArcApp).GetMethod("OnMcpSettingsChanged",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(handler);
        Assert.True(handler!.IsStatic);
        Assert.Equal(typeof(void), handler.ReturnType);

        // 不初始化应用/触发 StartIfEnabled 真实监听：静态处理器签名与事件订阅由上方源码断言共同保证。
        var parameters = handler.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(object), parameters[0].ParameterType);
        Assert.Equal(typeof(EventArgs), parameters[1].ParameterType);
    }

    [Fact]
    public void McpClientContract_IsAvailableWithoutNetworkAccess()
    {
        Assert.NotNull(typeof(McpHttpServer).GetProperty("Shared",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.NotNull(typeof(McpHttpServer).GetMethod("StartIfEnabled"));
        Assert.NotNull(typeof(McpHttpServer).GetMethod("Stop"));
        Assert.NotNull(typeof(McpHttpServer).GetProperty("IsRunning"));
        Assert.NotNull(typeof(McpHttpServer).GetProperty("LastError"));
        Assert.NotNull(typeof(McpHttpServer).GetProperty("Endpoint"));
        Assert.NotNull(typeof(McpHttpServer).GetField("DefaultHost"));
        Assert.Null(typeof(McpHttpServer).GetField("DefaultPort"));
        Assert.Equal(0, McpHttpServer.UnsetPort);
        Assert.True(McpHttpServer.IsValidPort(1));
        Assert.True(McpHttpServer.IsValidPort(65535));
        Assert.False(McpHttpServer.IsValidPort(McpHttpServer.UnsetPort));
        Assert.False(McpHttpServer.IsValidPort(65536));

        Assert.NotNull(typeof(McpHttpClient).GetMethod("NormalizeEndpoint"));
        Assert.NotNull(typeof(McpHttpClient).GetMethod("ConnectAsync"));
        Assert.NotNull(typeof(McpHttpClient).GetMethod("ListToolsAsync"));
        Assert.NotNull(typeof(McpHttpClient).GetMethod("CallToolAsync"));
        Assert.False(string.IsNullOrWhiteSpace(McpHttpClient.NormalizeEndpoint("127.0.0.1:8080")));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void LanguageResources_ContainAllMcpKeysWithNonEmptyValues(string culture)
    {
        var map = ReadLanguageMap(culture);
        foreach (var key in RequiredMcpKeys)
        {
            Assert.True(map.TryGetValue(key, out var value), $"Missing MCP language key '{key}' in {culture}");
            Assert.False(string.IsNullOrWhiteSpace(value), $"Empty MCP language key '{key}' in {culture}");
        }
        Assert.Equal("MCP", map["ArcMcpToolLabel"]);
    }

    [Fact]
    public void Readme_DocumentsMcpHttpServerClientAndLocalhostSafety()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains("## MCP (HTTP)", readme, StringComparison.Ordinal);
        var mcpSection = readme[readme.IndexOf("## MCP (HTTP)", StringComparison.Ordinal)..];
        Assert.Matches(@"小工具[」\s]*→\s*[「]?MCP", mcpSection);
        Assert.DoesNotContain("设置页提供内置 MCP Server", mcpSection, StringComparison.Ordinal);
        Assert.Contains("Streamable HTTP", readme, StringComparison.Ordinal);
        Assert.Contains("JSON-RPC 2.0", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1:8080/mcp", readme, StringComparison.Ordinal);
        Assert.Contains("无默认端口", readme, StringComparison.Ordinal);
        Assert.Contains("1-65535", readme, StringComparison.Ordinal);
        Assert.Contains("list_serial_ports", readme, StringComparison.Ordinal);
        Assert.Contains("send_serial_data", readme, StringComparison.Ordinal);
        Assert.Contains("list_scripts", readme, StringComparison.Ordinal);
        Assert.Contains("MCP Client", readme, StringComparison.Ordinal);
        Assert.Contains("0.0.0.0", readme, StringComparison.Ordinal);
        Assert.Contains("可信网络", readme, StringComparison.Ordinal);
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static string VariantOf(ArcButton button) =>
        button.GetType()
            .GetProperty("Variant", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(button)?.ToString() ?? "";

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
