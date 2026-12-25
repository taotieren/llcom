using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 UI 右侧一级 5 项 + 「小工具」二级 10 项 + Arc 新增 MCP 共 11 项结构，
/// 以及单选切换工具栏的行为验证。通过反射驱动真实 Build() 生成的按钮回调，并核对缓存中的页面实例。
/// </summary>
[Collection("LeftWorkspaceUi")]
public sealed class MultiColumnToolsTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly MethodInfo ActivateGroupMethod =
        typeof(MainPage).GetMethod("ActivateGroup", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo OnOpenToolRequestedMethod =
        typeof(MainPage).GetMethod("OnOpenToolRequested", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly Type ToolGroupType =
        typeof(MainPage).GetNestedType("ToolGroup", BindingFlags.NonPublic)!;

    private static readonly string[] LegacyGroupLabelsZh =
        { "快捷发送", "运行脚本", "在线脚本", "小工具", "关于" };
    private static readonly string[] LegacyGroupLabelsEn =
        { "Quick send", "Run script", "Online scripts", "Tools", "About" };
    // 前 10 项对齐旧 UI「小工具」二级菜单顺序，第 11 项为 Arc 新增的独立 MCP 工具页。
    private static readonly string[] LegacyToolLabelsZh =
    {
        "socket公共服务端", "本机TCP服务端", "本机UDP服务端", "socket客户端",
        "编码转换工具", "MQTT", "乱码修复", "串口监听", "曲线", "WinUSB",
        "MCP",
    };
    // 前 10 项对齐旧 UI「小工具」二级菜单顺序，第 11 项为 Arc 新增的独立 MCP 工具页。
    private static readonly string[] LegacyToolLabelsEn =
    {
        "Socket Public Server", "TCP Local Server", "UDP Local Server", "Socket Client",
        "Encoding Converter", "MQTT", "Garbled code fix", "Serial Monitor", "Chart", "WinUSB",
        "MCP",
    };

    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public void Dispose()
    {
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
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

    private static string StyleOf(object obj) =>
        obj.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj)?.ToString() ?? "";

    private static T? Prop<T>(object obj, string name) where T : class =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as T;

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n =>
            n.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? ""));

    private static string VariantOf(ArcButton button) =>
        button.GetType()
            .GetProperty("Variant", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(button)?.ToString() ?? "";

    private static List<ArcButton> Buttons(Node root) => Walk(root).OfType<ArcButton>().ToList();

    private static ArcButton FindButton(Node root, string label) =>
        Buttons(root).FirstOrDefault(b => TextOf(b) == label)
        ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static void ActivateGroup(MainPage page, string group) =>
        ActivateGroupMethod.Invoke(page, new[] { Enum.Parse(ToolGroupType, group) });

    /// <summary>右侧主面板：带 border-left 的顶层容器。</summary>
    private static Div FindPanel(Node root) => Walk(root).OfType<Div>()
        .First(d => StyleOf(d).Contains("border-left:1px solid var(--arc-border)", StringComparison.Ordinal)
                    && StyleOf(d).Contains("flex-direction:column", StringComparison.Ordinal));

    /// <summary>工作区与工具面板的父容器（中间行）：通过遍历控件树找到直接包含 panel 的 Div。</summary>
    private static Div FindMiddle(Node root)
    {
        var panel = FindPanel(root);
        return Walk(root).OfType<Div>()
            .First(d => d.Children is IEnumerable items && items.Cast<object>().Any(c => ReferenceEquals(c, panel)));
    }

    /// <summary>「小工具」二级菜单容器：panel 子节点依次为一级菜单、二级菜单、栏容器。</summary>
    private static Node FindSubRail(Node root)
    {
        var children = FindPanel(root).Children!.Cast<Node>().ToList();
        Assert.Equal(3, children.Count);
        return children[1];
    }

    /// <summary>工具栏容器：panel 的唯一直接 Div 子节点，弹性填满面板且不横向滚动。</summary>
    private static Div FindColumns(Node root) =>
        FindPanel(root).Children!.Cast<Node>().OfType<Div>().Last();

    /// <summary>栏容器直接子节点中的当前单栏：弹性填满、min-width:0、带纵向 ScrollViewer。</summary>
    private static List<Div> FindToolColumns(Node root)
    {
        var columns = FindColumns(root);
        return columns.Children!.Cast<Node>().OfType<Div>()
            .Where(d => StyleOf(d).Contains("flex:1", StringComparison.Ordinal)
                        && StyleOf(d).Contains("min-width:0", StringComparison.Ordinal)
                        && StyleOf(d).Contains("border-left:1px solid var(--arc-border)", StringComparison.Ordinal)
                        && Walk(d).OfType<ScrollViewer>().Any())
            .ToList();
    }

    private static bool HasHorizontalScroll(string style) =>
        style.Contains("overflow-x:auto", StringComparison.Ordinal) ||
        style.Contains("overflow-x:scroll", StringComparison.Ordinal);

    // 固定像素宽度指 width / max-width 上限；min-width 仅作极端窄窗口的保底，不算固定宽。
    private static bool HasFixedPixelWidth(string style) =>
        Regex.IsMatch(style, @"(?:^|;)\s*(?:max-)?width:\s*\d+px", RegexOptions.CultureInvariant);

    /// <summary>中间行工作区与工具面板按旧 UI 11* : 7* 弹性分配，仅保留保底 min-width。</summary>
    private static void AssertWorkspaceRatio(Node root)
    {
        var middle = FindMiddle(root);
        var middleStyle = StyleOf(middle);
        Assert.Contains("display:flex", middleStyle);
        Assert.False(HasHorizontalScroll(middleStyle), middleStyle);

        var children = middle.Children!.Cast<Node>().ToList();
        var workspace = children[0];
        var workspaceStyle = StyleOf(workspace);
        Assert.Contains("flex:11", workspaceStyle);
        Assert.Contains("min-width:420px", workspaceStyle);
        Assert.DoesNotContain("max-width", workspaceStyle);
        Assert.DoesNotContain("flex-shrink:0", workspaceStyle);
        Assert.False(HasFixedPixelWidth(workspaceStyle), workspaceStyle);
        Assert.False(HasHorizontalScroll(workspaceStyle), workspaceStyle);

        var panel = FindPanel(root);
        Assert.Same(panel, children[1]);
        var panelStyle = StyleOf(panel);
        Assert.Contains("flex:7", panelStyle);
        Assert.Contains("min-width:360px", panelStyle);
        Assert.DoesNotContain("max-width", panelStyle);
        Assert.False(HasFixedPixelWidth(panelStyle), panelStyle);
        Assert.False(HasHorizontalScroll(panelStyle), panelStyle);
    }

    private static void AssertNoHorizontalScroll(Node root)
    {
        AssertWorkspaceRatio(root);
        var panel = FindPanel(root);
        var rail = (Node)panel.Children!.Cast<Node>().First();
        Assert.Contains("flex-wrap:wrap", StyleOf(rail));
        Assert.False(HasHorizontalScroll(StyleOf(rail)), StyleOf(rail));

        var columns = FindColumns(root);
        Assert.False(HasHorizontalScroll(StyleOf(columns)), StyleOf(columns));
        Assert.Contains("min-width:0", StyleOf(columns));
        Assert.DoesNotContain("flex-wrap:nowrap", StyleOf(columns));

        if (panel.Children!.Cast<Node>().Count() == 3)
        {
            var subRail = FindSubRail(root);
            Assert.Contains("flex-wrap:wrap", StyleOf(subRail));
            Assert.DoesNotContain("flex-wrap:nowrap", StyleOf(subRail));
            Assert.False(HasHorizontalScroll(StyleOf(subRail)), StyleOf(subRail));
        }
    }

    /// <summary>
    /// 每栏的内容是 ScrollViewer（本身也继承自 Component），工具页组件挂在其 Children 内。
    /// 因此先定位 ScrollViewer，再取其中的页面组件，避免把滚动容器误当页面。
    /// </summary>
    private static Component ColumnPage(Div column)
    {
        var scroll = Walk(column).OfType<ScrollViewer>().FirstOrDefault()
            ?? throw new InvalidOperationException("Tool column has no ScrollViewer");
        return scroll.Children!.Cast<Node>().OfType<Component>()
            .FirstOrDefault(p => p is not ScrollViewer)
            ?? throw new InvalidOperationException("Tool column ScrollViewer has no page component");
    }

    private static List<Component> ColumnPages(Node root) =>
        FindToolColumns(root).Select(ColumnPage).ToList();

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void PrimaryGroups_MatchLegacyFiveTabsInOrder(string culture)
    {
        LanguageService.Instance.Load(culture);
        var expected = culture == "zh-CN" ? LegacyGroupLabelsZh : LegacyGroupLabelsEn;
        var root = Build(new MainPage());
        var panel = FindPanel(root);
        // 一级菜单是 panel 的第一个子节点，包含且仅包含 5 个按钮。
        var nav = (Node)panel.Children!.Cast<Node>().First();
        var labels = Buttons(nav).Select(TextOf).ToArray();

        Assert.Equal(expected, labels);
        Assert.DoesNotContain("设置", labels);
        Assert.DoesNotContain("Settings", labels);
        Assert.Equal("Primary", VariantOf(Buttons(nav)[0]));
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void SecondaryTools_MatchElevenTabsInOrder(string culture)
    {
        LanguageService.Instance.Load(culture);
        var expected = culture == "zh-CN" ? LegacyToolLabelsZh : LegacyToolLabelsEn;
        var page = new MainPage();
        ActivateGroup(page, "Tools");
        var panel = FindPanel(Build(page));

        // panel 子节点：一级菜单、二级菜单、栏容器。
        var nav = panel.Children!.Cast<Node>().ToList();
        Assert.Equal(3, nav.Count);
        var subRail = nav[1];
        var labels = Buttons(subRail).Select(TextOf).ToArray();

        Assert.Equal(expected, labels);
        Assert.DoesNotContain("设置", labels);
        Assert.DoesNotContain("Settings", labels);
        Assert.All(Buttons(subRail), b => Assert.Equal("Ghost", VariantOf(b)));
        Assert.Empty(FindToolColumns(Build(page)));
        var hint = culture == "zh-CN" ? "在上方二级菜单点选工具" : "Select a tool above to display";
        Assert.Contains(hint, TextOf(FindColumns(Build(page))));
    }

    [Fact]
    public void ToolsGroup_EmptyStateThenSelectShowsSingleColumn()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        Click(FindButton(Build(page), "小工具"));

        var empty = Build(page);
        Assert.Empty(FindToolColumns(empty));
        Assert.Contains("在上方二级菜单点选工具", TextOf(FindColumns(empty)));

        Click(FindButton(empty, "MQTT"));
        var mqttRoot = Build(page);
        Assert.Equal(new[] { typeof(MqttPage) }, ColumnPages(mqttRoot).Select(p => p!.GetType()).ToArray());
        var mqttButtons = Buttons(FindPanel(mqttRoot).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Primary", VariantOf(mqttButtons[5])); // MQTT
        Assert.Equal(1, mqttButtons.Count(b => VariantOf(b) == "Primary"));

        // 点选另一项切换为唯一显示的工具，前一项取消高亮。
        Click(FindButton(Build(page), "编码转换工具"));
        var convertRoot = Build(page);
        Assert.Equal(new[] { typeof(ConvertPage) }, ColumnPages(convertRoot).Select(p => p!.GetType()).ToArray());
        var convertButtons = Buttons(FindPanel(convertRoot).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Ghost", VariantOf(convertButtons[5]));
        Assert.Equal("Primary", VariantOf(convertButtons[4])); // 编码转换工具
        Assert.Equal(1, convertButtons.Count(b => VariantOf(b) == "Primary"));

        // 再次点击已选中项保持选中，按 TabControl 语义不关闭当前栏。
        Click(FindButton(convertRoot, "编码转换工具"));
        var stillSelected = Build(page);
        Assert.Equal(new[] { typeof(ConvertPage) }, ColumnPages(stillSelected).Select(p => p!.GetType()).ToArray());
        var stillButtons = Buttons(FindPanel(stillSelected).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Primary", VariantOf(stillButtons[4]));
        Assert.Equal(1, stillButtons.Count(b => VariantOf(b) == "Primary"));
    }

    [Fact]
    public void SwitchingPrimaryGroups_ShowsSingleColumn_AndPreservesToolsSelection()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        ActivateGroup(page, "Tools");
        Click(FindButton(Build(page), "曲线"));
        Click(FindButton(Build(page), "乱码修复"));

        // 二级菜单单选：最后点选的乱码修复为唯一显示栏，曲线取消高亮。
        var selected = Build(page);
        Assert.Equal(new[] { typeof(EncodingFixPage) }, ColumnPages(selected).Select(p => p!.GetType()).ToArray());
        var selectedButtons = Buttons(FindPanel(selected).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Ghost", VariantOf(selectedButtons[8])); // 曲线
        Assert.Equal("Primary", VariantOf(selectedButtons[6])); // 乱码修复
        Assert.Equal(1, selectedButtons.Count(b => VariantOf(b) == "Primary"));

        var expectedSingle = new (string Button, Type PageType)[]
        {
            ("快捷发送", typeof(QuickSendPage)),
            ("运行脚本", typeof(LuaPage)),
            ("在线脚本", typeof(OnlineScriptsPage)),
            ("关于", typeof(AboutPage)),
        };
        foreach (var (button, pageType) in expectedSingle)
        {
            Click(FindButton(Build(page), button));
            var single = Build(page);
            Assert.Equal(new[] { pageType }, ColumnPages(single).Select(p => p!.GetType()).ToArray());
            // 其它一级分组不展示二级菜单。
            Assert.Equal(2, FindPanel(single).Children!.Cast<Node>().Count());
        }

        // 切回「小工具」仍只保留之前单选的乱码修复，高亮唯一。
        Click(FindButton(Build(page), "小工具"));
        var restored = Build(page);
        Assert.Equal(new[] { typeof(EncodingFixPage) },
            ColumnPages(restored).Select(p => p!.GetType()).ToArray());
        var subButtons = Buttons(FindPanel(restored).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Ghost", VariantOf(subButtons[8])); // 曲线
        Assert.Equal("Primary", VariantOf(subButtons[6])); // 乱码修复
        Assert.Equal(1, subButtons.Count(b => VariantOf(b) == "Primary"));
    }

    [Fact]
    public void FourNetworkEntries_HaveDistinctInstancesModesAndInputs()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        ActivateGroup(page, "Tools");
        var pages = new List<Component>();
        for (var i = 0; i < 4; i++)
        {
            Click(FindButton(Build(page), LegacyToolLabelsZh[i]));
            var root = Build(page);
            Assert.Single(FindToolColumns(root));
            var subButtons = Buttons(FindPanel(root).Children!.Cast<Node>().ToList()[1]);
            Assert.Equal("Primary", VariantOf(subButtons[i]));
            Assert.Equal(1, subButtons.Count(b => VariantOf(b) == "Primary"));
            pages.Add(ColumnPages(root)[0]);
        }

        Assert.IsType<NetLabPage>(pages[0]);
        var tcpLocal = Assert.IsType<NetworkPage>(pages[1]);
        var udpLocal = Assert.IsType<NetworkPage>(pages[2]);
        var socketClient = Assert.IsType<NetworkPage>(pages[3]);
        Assert.NotSame(tcpLocal, udpLocal);
        Assert.NotSame(udpLocal, socketClient);
        Assert.NotSame(tcpLocal, socketClient);

        var kindField = typeof(NetworkPage).GetField("_kind", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(NetworkChannelKind.TcpServer, kindField.GetValue(tcpLocal));
        Assert.Equal(NetworkChannelKind.Udp, kindField.GetValue(udpLocal));
        Assert.Equal(NetworkChannelKind.TcpClient, kindField.GetValue(socketClient));

        // 每个实例的输入独立，改一个不影响其它实例。
        var payloadField = typeof(NetworkPage).GetField("_payload", BindingFlags.Instance | BindingFlags.NonPublic)!;
        payloadField.SetValue(tcpLocal, "tcp-local-payload");
        payloadField.SetValue(udpLocal, "udp-local-payload");
        payloadField.SetValue(socketClient, "socket-client-payload");
        Assert.Equal("tcp-local-payload", payloadField.GetValue(tcpLocal));
        Assert.Equal("udp-local-payload", payloadField.GetValue(udpLocal));
        Assert.Equal("socket-client-payload", payloadField.GetValue(socketClient));

        // 三个本机网络入口可见其各自的模式下拉初始选中项，不全为同一模式。
        // NetworkPage 每页有两个 3 项 ComboBox（模式在前、协议在后），按页各取第一个即「模式」下拉。
        var modeIndexes = pages.Skip(1)
            .Select(p => Walk(Build(p)).OfType<ComboBox>()
                .First(c => (c.ItemsSource as string[])?.Length == 3)
                .DefaultSelectedIndex)
            .ToArray();
        Assert.Equal(new[] { 1, 2, 0 }, modeIndexes);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void SecondaryToolsRail_WrapsAllElevenButtonsWithoutHorizontalScroll(string culture)
    {
        LanguageService.Instance.Load(culture);
        var expected = culture == "zh-CN" ? LegacyToolLabelsZh : LegacyToolLabelsEn;
        var page = new MainPage();
        ActivateGroup(page, "Tools");

        var root = Build(page);
        var subRail = FindSubRail(root);
        var style = StyleOf(subRail);
        Assert.Contains("flex-wrap:wrap", style);
        Assert.DoesNotContain("flex-wrap:nowrap", style);
        Assert.False(HasHorizontalScroll(style), style);
        Assert.Equal(expected, Buttons(subRail).Select(TextOf).ToArray());
        Assert.All(Buttons(subRail), b => Assert.Equal("Ghost", VariantOf(b)));
        AssertNoHorizontalScroll(root);
    }

    [Fact]
    public void EachSelectedTool_ShowsSingleElasticColumnWithoutHorizontalScroll()
    {
        LanguageService.Instance.Load("zh-CN");
        var expectedTypes = new[]
        {
            typeof(NetLabPage), typeof(NetworkPage), typeof(NetworkPage), typeof(NetworkPage),
            typeof(ConvertPage), typeof(MqttPage), typeof(EncodingFixPage), typeof(SerialMonitorPage),
            typeof(PlotPage), typeof(UsbPage), typeof(McpPage),
        };
        for (var i = 0; i < LegacyToolLabelsZh.Length; i++)
        {
            var scenarioPage = new MainPage();
            ActivateGroup(scenarioPage, "Tools");
            Click(FindButton(Build(scenarioPage), LegacyToolLabelsZh[i]));

            var root = Build(scenarioPage);
            AssertNoHorizontalScroll(root);
            var column = Assert.Single(FindToolColumns(root));
            Assert.Equal(expectedTypes[i], ColumnPage(column).GetType());
            var style = StyleOf(column);
            Assert.Contains("flex:1", style);
            Assert.Contains("min-width:0", style);
            Assert.False(HasFixedPixelWidth(style), style);
            var scroll = Walk(column).OfType<ScrollViewer>().FirstOrDefault();
            Assert.NotNull(scroll);
            Assert.Contains("min-width:0", StyleOf(scroll!));
            var subButtons = Buttons(FindSubRail(root));
            Assert.Equal("Primary", VariantOf(subButtons[i]));
            Assert.Equal(1, subButtons.Count(b => VariantOf(b) == "Primary"));
        }
    }

    [Fact]
    public void SingleColumn_ScrollsIndependently_AndNoWidthControlExists()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        ActivateGroup(page, "Tools");
        var instances = new HashSet<Component>();
        foreach (var label in LegacyToolLabelsZh)
        {
            Click(FindButton(Build(page), label));
            var stepRoot = Build(page);
            var column = Assert.Single(FindToolColumns(stepRoot));
            Assert.NotNull(Walk(column).OfType<ScrollViewer>().FirstOrDefault());
            instances.Add(ColumnPage(column));
        }

        var root = Build(page);
        Assert.Equal(11, instances.Count);
        Assert.Single(FindToolColumns(root));
        Assert.False(HasHorizontalScroll(StyleOf(FindColumns(root))));
        Assert.DoesNotContain(Buttons(root), b =>
        {
            var text = TextOf(b);
            return text.Contains("宽度") || text == "ArcToolsWidth";
        });
    }

    [Fact]
    public void OpenSettings_ShowsSingleSettingsColumnOutsideMenus()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        ActivateGroup(page, "Tools");
        Click(FindButton(Build(page), "MQTT"));

        OnOpenToolRequestedMethod.Invoke(page, new object?[] { null, "Settings" });
        var settingsRoot = Build(page);
        Assert.Equal(new[] { typeof(SettingsPage) }, ColumnPages(settingsRoot).Select(p => p!.GetType()).ToArray());
        var nav = FindPanel(settingsRoot).Children!.Cast<Node>().ToList();
        Assert.Equal(2, nav.Count); // 设置打开时不显示二级菜单
        Assert.Equal(5, Buttons(nav[0]).Count);

        // 返回后恢复之前单选的小工具栏，高亮唯一。
        Click(FindButton(settingsRoot, "返回"));
        var restored = Build(page);
        Assert.Equal(new[] { typeof(MqttPage) }, ColumnPages(restored).Select(p => p!.GetType()).ToArray());
        var subButtons = Buttons(FindPanel(restored).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Primary", VariantOf(subButtons[5])); // MQTT
        Assert.Equal(1, subButtons.Count(b => VariantOf(b) == "Primary"));

        // 通过工具导航入口打开的工具同样走单选。
        OnOpenToolRequestedMethod.Invoke(page, new object?[] { null, "Plot" });
        var plotRoot = Build(page);
        Assert.Equal(new[] { typeof(PlotPage) }, ColumnPages(plotRoot).Select(p => p!.GetType()).ToArray());
        var plotButtons = Buttons(FindPanel(plotRoot).Children!.Cast<Node>().ToList()[1]);
        Assert.Equal("Primary", VariantOf(plotButtons[8])); // 曲线
        Assert.Equal(1, plotButtons.Count(b => VariantOf(b) == "Primary"));
    }

    [Fact]
    public void WorkspaceKeepsMinWidthAndSendRowWraps()
    {
        var workspace = typeof(MainPage).GetMethod("BuildWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(new MainPage(), null)!;
        var style = StyleOf(workspace);
        Assert.Contains("min-width:420px", style);
        Assert.Contains("flex:11", style);
        Assert.DoesNotContain("max-width", style);
        Assert.DoesNotContain("flex-shrink:0", style);
        Assert.False(HasFixedPixelWidth(style), style);
        Assert.False(HasHorizontalScroll(style), style);
        var sendRoot = Build(new SendPage());
        Assert.Contains("flex-shrink:0", StyleOf(sendRoot));
        // flex-wrap:wrap 在发送操作行 Div 上，而非 SendPage 根容器 Div 上（SendPage.cs:107-111）。
        Assert.Contains(Walk(sendRoot).OfType<Div>(), d =>
            StyleOf(d).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && StyleOf(d).Contains("border:1px solid var(--arc-border)", StringComparison.Ordinal));
    }

    [Fact]
    public void WorkspaceAndToolPanel_FollowLegacyElevenToSevenRatio()
    {
        var root = Build(new MainPage());
        AssertWorkspaceRatio(root);
        var middle = FindMiddle(root);
        var leftStyle = StyleOf(middle.Children!.Cast<Node>().First());
        var rightStyle = StyleOf(FindPanel(root));
        var leftFlex = int.Parse(Regex.Match(leftStyle, @"(?:^|;)\s*flex:\s*(\d+)").Groups[1].Value);
        var rightFlex = int.Parse(Regex.Match(rightStyle, @"(?:^|;)\s*flex:\s*(\d+)").Groups[1].Value);
        Assert.Equal(11, leftFlex);
        Assert.Equal(7, rightFlex);
        // 对齐旧 UI 11* : 7*（约 61% : 39%），1100px 窗口下左约 672px、右约 428px。
        Assert.Equal(11.0 / 18.0, (double)leftFlex / (leftFlex + rightFlex), 5);
        Assert.False(HasFixedPixelWidth(leftStyle), leftStyle);
        Assert.False(HasFixedPixelWidth(rightStyle), rightStyle);
        Assert.DoesNotContain(Buttons(root), b =>
        {
            var text = TextOf(b);
            return text.Contains("宽度") || text == "ArcToolsWidth";
        });
    }

    [Fact]
    public void PrimaryRail_FitsAllFiveButtonsWithoutHorizontalScrollInEveryGroup()
    {
        LanguageService.Instance.Load("zh-CN");
        var page = new MainPage();
        foreach (var group in new[] { "QuickSend", "Lua", "OnlineScripts", "Tools", "About" })
        {
            ActivateGroup(page, group);
            var root = Build(page);
            AssertNoHorizontalScroll(root);
            var panel = FindPanel(root);
            var style = StyleOf(panel);
            Assert.Contains("flex:7", style);
            Assert.Contains("min-width:360px", style);
            Assert.False(HasFixedPixelWidth(style), style);
            var rail = (Node)panel.Children!.Cast<Node>().First();
            Assert.Contains("flex-wrap:wrap", StyleOf(rail));
            Assert.False(HasHorizontalScroll(StyleOf(rail)));
            Assert.Equal(5, Buttons(rail).Count);
            if (group == "Tools")
            {
                // 「小工具」未点选二级项时为空态提示，不渲染工具栏（MainPage.cs:286-295）。
                Assert.Empty(FindToolColumns(root));
                Assert.Contains("在上方二级菜单点选工具", TextOf(FindColumns(root)));
            }
            else
            {
                // 非「小工具」分组始终只有单栏，同样弹性填满面板而不固定宽度。
                var columns = FindToolColumns(root);
                Assert.Single(columns);
                Assert.False(HasFixedPixelWidth(StyleOf(columns[0])));
            }
        }

        // 设置入口也保持弹性面板、无横向滚动，且渲染单栏。
        OnOpenToolRequestedMethod.Invoke(page, new object?[] { null, "Settings" });
        var settingsRoot = Build(page);
        AssertNoHorizontalScroll(settingsRoot);
        var settingsColumns = FindToolColumns(settingsRoot);
        Assert.Single(settingsColumns);
        Assert.Contains("flex:1", StyleOf(settingsColumns[0]));
        Assert.Contains("min-width:0", StyleOf(settingsColumns[0]));
        Assert.False(HasFixedPixelWidth(StyleOf(settingsColumns[0])));
    }
}
