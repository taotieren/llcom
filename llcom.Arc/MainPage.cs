using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using UiOrientation = AwAUI.Controls.Primitives.Orientation;

namespace Llcom.Arc;

public sealed class MainPage : Component
{
    // 布局：对齐旧 UI MainWindow.xaml:47-51 的 11* : 7* 比例，左侧工作区 flex:11、
    // 右侧工具面板 flex:7（分别保底 420px / 360px，无 max-width 上限与拖动分隔条）；
    // 面板内一次只显示当前选中栏（flex:1; min-width:0），全窗口不做横向滚动。

    private enum Tool
    {
        QuickSend,
        Lua,
        OnlineScripts,
        About,
        Settings,
        // 旧 UI 「小工具」内 10 项：前四项各对应独立页面实例；第 11 项为新增的独立 MCP 工具页。
        NetLab,
        TcpLocalServer,
        UdpLocalServer,
        SocketClient,
        Convert,
        Mqtt,
        EncodingFix,
        SerialMonitor,
        Plot,
        WinUsb,
        Mcp,
    }

    /// <summary>旧 UI 右侧一级 TabControl 的 5 项顺序。</summary>
    private enum ToolGroup
    {
        QuickSend,
        Lua,
        OnlineScripts,
        Tools,
        About,
    }

    private sealed record ToolGroupInfo(
        ToolGroup Group, string LabelKey, string LabelFallback,
        AwAUI.Svg.SvgDocument Icon, Tool SingleTool);

    private sealed record ToolInfo(
        string LabelKey, string LabelFallback,
        AwAUI.Svg.SvgDocument Icon, Tool Tool);

    /// <summary>一级 5 项：快捷发送 / 运行脚本 / 在线脚本 / 小工具 / 关于，与旧 UI 顺序、标签一致。</summary>
    private static readonly IReadOnlyList<ToolGroupInfo> Groups = new[]
    {
        new ToolGroupInfo(ToolGroup.QuickSend, "QuickSendCard", "Quick send", ArcIcons.Zap, Tool.QuickSend),
        new ToolGroupInfo(ToolGroup.Lua, "LuaCard", "Run script", ArcIcons.Code, Tool.Lua),
        new ToolGroupInfo(ToolGroup.OnlineScripts, "ArcOnlineScripts", "Online scripts", ArcIcons.Globe, Tool.OnlineScripts),
        new ToolGroupInfo(ToolGroup.Tools, "ToolsTab", "Tools", ArcIcons.Wrench, Tool.NetLab),
        new ToolGroupInfo(ToolGroup.About, "AboutCard", "About", ArcIcons.Info, Tool.About),
    };

    /// <summary>「小工具」二级 11 项：前 10 项与旧 UI MainWindow.xaml:782-813 顺序、标签一一对应，末尾追加 MCP。</summary>
    private static readonly IReadOnlyList<ToolInfo> UtilityTools = new[]
    {
        new ToolInfo("TcpTabTitle", "Socket Public Server", ArcIcons.Globe, Tool.NetLab),
        new ToolInfo("TcpLocalTabTitle", "TCP Local Server", ArcIcons.Globe, Tool.TcpLocalServer),
        new ToolInfo("UdpLocalTabTitle", "UDP Local Server", ArcIcons.Globe, Tool.UdpLocalServer),
        new ToolInfo("TcpClientTitle", "Socket Client", ArcIcons.Globe, Tool.SocketClient),
        new ToolInfo("EncodingToolsTab", "Encoding Converter", ArcIcons.Replace, Tool.Convert),
        new ToolInfo("MQTT", "MQTT", ArcIcons.Cloud, Tool.Mqtt),
        new ToolInfo("EncodingFixHeader", "Garbled code fix", ArcIcons.Wrench, Tool.EncodingFix),
        new ToolInfo("SerialMonitorHeader", "Serial Monitor", ArcIcons.Activity, Tool.SerialMonitor),
        new ToolInfo("PlotHeader", "Chart", ArcIcons.ChartLine, Tool.Plot),
        new ToolInfo("WinUSB", "WinUSB", ArcIcons.Cpu, Tool.WinUsb),
        new ToolInfo("ArcMcpToolLabel", "MCP", ArcIcons.Globe, Tool.Mcp),
    };

    private ToolGroup _activeGroup = ToolGroup.QuickSend;
    // 「更多设置」入口（ToolNavigationService.OpenSettings）打开独立 Settings 栏，不进入一级/二级菜单。
    private bool _settingsVisible;
    private bool _toolsVisible = true;
    // 「小工具」二级菜单当前单选的工具栏；切到其它一级分组或打开设置时保留选择。
    private Tool? _activeTool;

    // 按 Tool 缓存实例：切页/语言切换复用同一组件，四个网络入口拥有各自独立实例与输入，
    // 同时保留 PlotPage 主题索引、MqttPage QoS、OnlineScriptsPage/AboutPage 单次加载守卫。
    private readonly Dictionary<Tool, Component> _toolPages = new();
    private readonly DataPage _dataPage = new();
    private readonly SendPage _sendPage = new();
    private readonly StatusBar _statusBar = new();

    protected override void OnMount()
    {
        if (Root is { } root) ThemeService.ApplyToRoot(root);
        LanguageService.Instance.Changed += OnLanguageChanged;
        ToolNavigationService.OpenToolRequested += OnOpenToolRequested;
    }

    protected override void OnUnmount()
    {
        LanguageService.Instance.Changed -= OnLanguageChanged;
        ToolNavigationService.OpenToolRequested -= OnOpenToolRequested;
    }

    protected override Node Build()
    {
        var shell = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; width:100%; height:100%; min-height:100%; background:var(--arc-background); color:var(--arc-foreground);",
        };
        shell.OnKeyDownCapture = e =>
        {
            if (e.PhysicalKey == PhysicalKey.Enter &&
                (e.Modifiers & KeyModifiers.Control) != 0)
            {
                // 阻止默认编辑行为：否则 SendPage 的输入框 OnSubmit 会再次触发 Send() 造成重复发送。
                e.PreventDefault();
                SendActionService.RequestSend();
                return;
            }

            // 对齐旧 UI MainWindow.xaml.cs:1447-1495：终端按键只在终端显示区获焦时生效，
            // 避免标题栏/状态栏/按钮获焦时把 Space/Backspace/Ctrl+A..Z 误发到串口。
            if (Global.setting.terminal && Global.uart.IsOpen() &&
                IsTerminalDisplay(e.Target) && SendTerminalKey(e))
                e.PreventDefault();
        };

        shell.Children!.Add(BuildHeader());

        var middle = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex:1; min-height:0; min-width:0;",
        };
        middle.Children!.Add(BuildWorkspace());
        if (_toolsVisible)
            middle.Children!.Add(BuildToolPanel());
        shell.Children!.Add(middle);

        shell.Children!.Add(_statusBar);
        return shell;
    }

    private Node BuildHeader()
    {
        var header = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; justify-content:space-between; gap:16px; padding:14px 20px; border-bottom:1px solid var(--arc-border); background:var(--arc-surface);",
        };

        var brand = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; gap:12px;",
        };
        brand.Children!.Add(new AwAUI.UI.Icon(ArcIcons.House) { Size = "22px", Label = "LLCOM" });
        var title = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; gap:2px;",
        };
        title.Children!.Add(new Span(ViewHelpers.L("AppTitle", "LLCOM - Debug serial port with Lua!"))
        {
            Style = "font-size:18px; font-weight:600;",
        });
        title.Children!.Add(new Span(ViewHelpers.L("AboutSubTitle", "Debug serial port with Lua scripts"))
        {
            Style = "font-size:12px; color:var(--arc-text-muted);",
        });
        brand.Children!.Add(title);
        header.Children!.Add(brand);

        var actions = ViewHelpers.Row(8);
        actions.Children!.Add(CreateBadge(PlatformInfo.RuntimeDescription, BadgeVariant.Secondary));
        actions.Children!.Add(CreateBadge(
            DeviceState.Shared.LuaRunning
                ? ViewHelpers.L("ArcLuaRunning", "Lua running")
                : ViewHelpers.L("ArcLuaIdle", "Lua idle"),
            DeviceState.Shared.LuaRunning ? BadgeVariant.Success : BadgeVariant.Outline));
        actions.Children!.Add(ViewHelpers.IconButton(
            _toolsVisible ? ViewHelpers.L("ArcHideTools", "Hide tools") : ViewHelpers.L("ArcShowTools", "Show tools"),
            _toolsVisible ? ArcIcons.PanelRightClose : ArcIcons.PanelRight,
            () =>
            {
                _toolsVisible = !_toolsVisible;
                Invalidate();
            },
            ButtonVariant.Ghost));
        header.Children!.Add(actions);
        return header;
    }

    private Node BuildWorkspace()
    {
        var workspace = new StackPanel
        {
            Children = new NodeList(),
            Orientation = UiOrientation.Vertical,
            Spacing = 8,
            // 对齐旧 UI 11* : 7*：左侧工作区 flex:11（约 61%），保底 420px、不设宽度上限，无横向滚动。
            Style = "flex:11; min-width:420px; padding:12px;",
        };

        var terminal = new Div
        {
            Children = new NodeList(),
            Style = "flex:1; min-height:0; overflow:auto;",
        };
        terminal.Children!.Add(_dataPage);
        workspace.Children!.Add(terminal);
        workspace.Children!.Add(_sendPage);
        return workspace;
    }

    private Node BuildToolPanel()
    {
        var toolsGroup = !_settingsVisible && _activeGroup == ToolGroup.Tools;
        // 面板不设固定像素宽度：以 flex:7 对应旧 UI 7*（约 39%），保底 360px，内部只显示当前选中单栏，无横向滚动。
        var panel = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex:7; min-width:360px; flex-direction:column; min-height:0; border-left:1px solid var(--arc-border); background:var(--arc-surface);",
        };

        // 一级菜单：旧 UI 5 个 TabItem，单选切换；始终完整可见，极窄时换行兜底。
        var rail = new StackPanel
        {
            Children = new NodeList(),
            Orientation = UiOrientation.Horizontal,
            Spacing = 6,
            Style = "padding:12px; border-bottom:1px solid var(--arc-border); flex-wrap:wrap;",
        };
        foreach (var item in Groups)
        {
            rail.Children!.Add(ViewHelpers.IconButton(
                ViewHelpers.L(item.LabelKey, item.LabelFallback),
                item.Icon,
                () => ActivateGroup(item.Group),
                !_settingsVisible && item.Group == _activeGroup ? ButtonVariant.Primary : ButtonVariant.Ghost));
        }
        panel.Children!.Add(rail);

        // 二级菜单：仅「小工具」展开，旧 UI 10 项顺序 + 追加 MCP；单选切换，高亮表示当前显示的工具。
        if (toolsGroup)
        {
            var subRail = new StackPanel
            {
                Children = new NodeList(),
                Orientation = UiOrientation.Horizontal,
                Spacing = 4,
                Style = "padding:8px 12px; border-bottom:1px solid var(--arc-border); flex-wrap:wrap;",
            };
            foreach (var item in UtilityTools)
            {
                subRail.Children!.Add(new Div
                {
                    Children = new NodeList
                    {
                        ViewHelpers.IconButton(
                            ViewHelpers.L(item.LabelKey, item.LabelFallback),
                            item.Icon,
                            () => SelectTool(item.Tool),
                            _activeTool == item.Tool ? ButtonVariant.Primary : ButtonVariant.Ghost),
                    },
                    Style = "flex-shrink:0;",
                });
            }
            panel.Children!.Add(subRail);
        }

        var columns = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:row; flex:1; min-width:0; min-height:0; overflow-y:hidden;",
        };
        if (_settingsVisible)
        {
            columns.Children!.Add(BuildColumn(Tool.Settings, showBack: true));
        }
        else if (toolsGroup)
        {
            if (_activeTool is { } activeTool)
            {
                columns.Children!.Add(BuildColumn(activeTool));
            }
            else
            {
                columns.Children!.Add(new Span(ViewHelpers.L("ArcSelectToolsHint", "Select a tool above to display"))
                {
                    Style = "padding:16px; color:var(--arc-text-muted); font-size:13px;",
                });
            }
        }
        else
        {
            var group = Groups.First(g => g.Group == _activeGroup);
            columns.Children!.Add(BuildColumn(group.SingleTool));
        }
        panel.Children!.Add(columns);
        return panel;
    }

    private Node BuildColumn(Tool tool, bool showBack = false)
    {
        var column = new Div
        {
            Children = new NodeList(),
            // 单栏弹性填满面板宽度，不设固定宽度、不做横向滚动。
            Style = "display:flex; flex:1; min-width:0; flex-direction:column; min-height:0; border-left:1px solid var(--arc-border);",
        };
        if (showBack)
        {
            var backRow = new Div
            {
                Children = new NodeList(),
                Style = "padding:8px 12px; border-bottom:1px solid var(--arc-border);",
            };
            backRow.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("ArcBack", "Back"),
                () =>
                {
                    _settingsVisible = false;
                    Invalidate();
                },
                ButtonVariant.Ghost));
            column.Children!.Add(backRow);
        }
        var content = new ScrollViewer
        {
            Children = new NodeList(),
            Style = "flex:1; min-width:0; min-height:0; padding:12px;",
        };
        content.Children!.Add(BuildTool(tool));
        column.Children!.Add(content);
        return column;
    }

    /// <summary>
    /// 切换一级分组：快捷发送 / 运行脚本 / 在线脚本 / 关于 各自展示对应单栏；
    /// 切到「小工具」时保留用户已点选的工具栏，若无则显示空态提示，不自动打开任何工具。
    /// </summary>
    private void ActivateGroup(ToolGroup group)
    {
        _activeGroup = group;
        _settingsVisible = false;
        Invalidate();
    }

    /// <summary>二级菜单单选：点哪个显示哪个，再次点已选中项保持选中，同旧 UI TabControl 语义。</summary>
    private void SelectTool(Tool tool)
    {
        if (!UtilityTools.Any(t => t.Tool == tool)) return;
        _activeTool = tool;
        Invalidate();
    }

    private Node BuildTool(Tool tool)
    {
        if (!_toolPages.TryGetValue(tool, out var page))
        {
            page = CreateToolPage(tool);
            _toolPages[tool] = page;
        }
        return page;
    }

    private static Component CreateToolPage(Tool tool) => tool switch
    {
        Tool.QuickSend => new QuickSendPage(),
        Tool.Lua => new LuaPage(),
        Tool.OnlineScripts => new OnlineScriptsPage(),
        Tool.About => new AboutPage(),
        Tool.Settings => new SettingsPage(),
        Tool.NetLab => new NetLabPage(),
        // 旧 UI 三个本机网络入口各有独立实例与初始模式。
        Tool.TcpLocalServer => new NetworkPage(NetworkChannelKind.TcpServer),
        Tool.UdpLocalServer => new NetworkPage(NetworkChannelKind.Udp),
        Tool.SocketClient => new NetworkPage(NetworkChannelKind.TcpClient),
        Tool.Convert => new ConvertPage(),
        Tool.Mqtt => new MqttPage(),
        Tool.EncodingFix => new EncodingFixPage(),
        Tool.SerialMonitor => new SerialMonitorPage(),
        Tool.Plot => new PlotPage(),
        Tool.WinUsb => new UsbPage(),
        Tool.Mcp => new McpPage(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
    };

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // 缓存实例复用时主动刷新已挂载页面，确保语言切换后文本重建。
        InvalidateCached(_dataPage);
        InvalidateCached(_sendPage);
        InvalidateCached(_statusBar);
        foreach (var page in _toolPages.Values)
            InvalidateCached(page);
        Invalidate();
    }

    private static readonly MethodInfo ComponentInvalidate =
        typeof(Component).GetMethod("Invalidate", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void InvalidateCached(Component page)
    {
        // Component.Invalidate 是 protected，跨兄弟组件需经反射调用；仅刷新已挂载实例。
        if (page.IsMounted) ComponentInvalidate.Invoke(page, null);
    }

    private void OnOpenToolRequested(object? sender, string tool)
    {
        if (tool == nameof(Tool.Settings))
        {
            _settingsVisible = true;
            _toolsVisible = true;
            Invalidate();
            return;
        }
        if (tool == nameof(Tool.QuickSend))
        {
            ActivateGroup(ToolGroup.QuickSend);
            _toolsVisible = true;
            return;
        }
        // 按工具名解析：覆盖二级菜单 11 项（含 "Mcp"），自动切到「小工具」并单选该工具。
        if (Enum.TryParse(tool, out Tool parsed) && UtilityTools.Any(t => t.Tool == parsed))
        {
            _activeGroup = ToolGroup.Tools;
            _settingsVisible = false;
            _activeTool = parsed;
            _toolsVisible = true;
            Invalidate();
        }
    }

    private static bool IsTerminalDisplay(Element? element)
    {
        for (var current = element; current is not null; current = current.Parent)
        {
            if (current.Id == DataPage.TerminalDisplayId || current.HasClass(DataPage.TerminalDisplayId))
                return true;
        }
        return false;
    }

    private static bool SendTerminalKey(KeyEvent e)
    {
        try
        {
            if (e.PhysicalKey == PhysicalKey.Space)
            {
                Global.uart.SendData(new byte[] { 0x20 });
                return true;
            }
            if (e.PhysicalKey == PhysicalKey.Backspace)
            {
                Global.uart.SendData(new byte[] { 0x08 });
                return true;
            }
            if ((e.Modifiers & KeyModifiers.Control) != 0 &&
                e.PhysicalKey >= PhysicalKey.KeyA && e.PhysicalKey <= PhysicalKey.KeyZ)
            {
                var code = (byte)(1 + e.PhysicalKey - PhysicalKey.KeyA);
                Global.uart.SendData(new byte[] { code });
                return true;
            }

            var text = ResolveTerminalText(e);
            if (text is not null)
            {
                Global.uart.SendData(Global.GetEncoding().GetBytes(text));
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add($"Terminal input failed: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// 还原终端可打印文本：对齐旧 UI uartDataFlowDocument_PreviewTextInput 用设置编码发送整串的语义。
    /// e.Text 非空（IME 上屏/多字符/中文）时逐字符过滤控制字符后整串返回；
    /// AwAUI 真实键盘事件中 Text 为 null（OnTextInput 只投递给可编辑 InputElement），
    /// 此时回退到 KeyNames/KeyValues 生成的单字符 Key（已按 Shift 转换大小写与符号），
    /// 仅接受单个可打印字符以排除 "Enter" 等逻辑键名。
    /// </summary>
    public static string? ResolveTerminalText(KeyEvent e)
    {
        if ((e.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
            return null;
        if (!string.IsNullOrEmpty(e.Text))
        {
            var printable = new string(e.Text.Where(c => !char.IsControl(c)).ToArray());
            return printable.Length > 0 ? printable : null;
        }
        return !string.IsNullOrEmpty(e.Key) && e.Key.Length == 1 && !char.IsControl(e.Key[0])
            ? e.Key
            : null;
    }

    private static Badge CreateBadge(string text, BadgeVariant variant)
    {
        var badge = new Badge { Children = new NodeList(), Variant = variant };
        badge.Children!.Add(new Span(text));
        return badge;
    }
}
