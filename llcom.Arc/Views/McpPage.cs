using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 右侧「小工具」中的独立 MCP 工具页：内置 HTTP MCP 服务端与客户端配置与调用。
/// 服务端启停由 Global.setting.Save() 触发 Settings.Changed → LlcomArcApp 的生命周期处理器完成，
/// 本页只负责设置值清洗、状态展示以及客户端会话管理。
/// </summary>
public sealed class McpPage : Component
{
    private bool _selfEditing;
    private string _state = "";
    private McpHttpClient.McpClientSession? _mcpSession;
    private IReadOnlyList<McpToolInfo> _mcpTools = Array.Empty<McpToolInfo>();
    private string _mcpToolName = "";
    private string _mcpArguments = "{}";
    private string _mcpClientDisplay = "";

    protected override void OnMount()
    {
        _state = CaptureState();
        Settings.Changed += OnSettingsChanged;
        McpHttpServer.Shared.StateChanged -= OnMcpServerStateChanged;
        McpHttpServer.Shared.StateChanged += OnMcpServerStateChanged;
    }

    protected override void OnUnmount()
    {
        Settings.Changed -= OnSettingsChanged;
        McpHttpServer.Shared.StateChanged -= OnMcpServerStateChanged;
    }

    protected override Node Build()
    {
        var setting = Global.setting;
        _state = CaptureState();

        var mcpEnabled = Check("ArcMcpEnabled", "Enable MCP HTTP server", setting.mcpEnabled,
            value => setting.mcpEnabled = value);

        var mcpHost = new TextBox
        {
            Text = setting.mcpHost,
            Watermark = McpHttpServer.DefaultHost,
        };
        mcpHost.TextChanged = text => Update(() =>
            setting.mcpHost = string.IsNullOrWhiteSpace(text) ? McpHttpServer.DefaultHost : text.Trim());

        var mcpPort = new TextBox
        {
            Text = McpHttpServer.IsValidPort(setting.mcpPort)
                ? setting.mcpPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "",
            Watermark = "1-65535",
        };
        mcpPort.TextChanged = text => Update(() =>
        {
            var parsed = int.TryParse(text, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : McpHttpServer.UnsetPort;
            setting.mcpPort = McpHttpServer.NormalizePort(parsed);
        });

        var mcpServerStatus = McpHttpServer.Shared.IsRunning
            ? ViewHelpers.L("ArcMcpRunning", "MCP endpoint: ") + McpHttpServer.Shared.Endpoint
            : setting.mcpEnabled && !McpHttpServer.IsValidPort(setting.mcpPort)
                ? ViewHelpers.L("ArcMcpPortRequired", "Set a listen port (1-65535) to start the MCP server")
                : !string.IsNullOrWhiteSpace(McpHttpServer.Shared.LastError)
                    ? ViewHelpers.L("ArcMcpError", "MCP start failed: ") + McpHttpServer.Shared.LastError
                    : ViewHelpers.L("ArcMcpStopped", "MCP server disabled");

        var mcpClientUrl = new TextBox
        {
            Text = setting.mcpClientUrl,
            Watermark = "http://127.0.0.1:<port>/mcp",
        };
        mcpClientUrl.TextChanged = text => Update(() =>
            setting.mcpClientUrl = McpHttpClient.NormalizeEndpoint(text));

        var mcpToolName = new TextBox
        {
            Text = _mcpToolName,
            Watermark = ViewHelpers.L("ArcMcpClientToolName", "Tool name"),
        };
        mcpToolName.TextChanged = text => _mcpToolName = text;

        var mcpArguments = new TextBox
        {
            Text = _mcpArguments,
            Watermark = ViewHelpers.L("ArcMcpClientArguments", "Arguments (JSON)"),
        };
        mcpArguments.TextChanged = text => _mcpArguments = text;

        var mcpClientDisplay = new TextBox
        {
            Text = _mcpClientDisplay,
            Watermark = ViewHelpers.L("ArcMcpClientResult", "Result"),
            AcceptsReturn = true,
            IsReadOnly = true,
            Style = "min-width:0; width:100%; height:120px; --aw-textarea-height:120px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };

        var mcpClientActions = ViewHelpers.Row(8);
        mcpClientActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcMcpClientConnect", "Connect & list tools"),
            () => _ = ConnectMcpClientAsync(McpHttpClient.NormalizeEndpoint(Global.setting.mcpClientUrl)),
            ButtonVariant.Primary));
        mcpClientActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcMcpClientCall", "Call tool"),
            () => _ = CallMcpToolAsync(),
            ButtonVariant.Secondary));
        mcpClientActions.Style = "flex-wrap:wrap;";

        var mcpServer = ViewHelpers.Column(8);
        mcpServer.Children!.Add(mcpEnabled);
        ViewHelpers.AddLabeled(mcpServer, ViewHelpers.L("ArcMcpHost", "Listen host"), mcpHost);
        ViewHelpers.AddLabeled(mcpServer, ViewHelpers.L("ArcMcpPort", "Listen port"), mcpPort);
        mcpServer.Children!.Add(ViewHelpers.Text(mcpServerStatus));

        var mcpClient = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(mcpClient, ViewHelpers.L("ArcMcpClientUrl", "Server endpoint URL"), mcpClientUrl);
        mcpClient.Children!.Add(mcpClientActions);
        ViewHelpers.AddLabeled(mcpClient, ViewHelpers.L("ArcMcpClientToolName", "Tool name"), mcpToolName);
        ViewHelpers.AddLabeled(mcpClient, ViewHelpers.L("ArcMcpClientArguments", "Arguments (JSON)"), mcpArguments);
        ViewHelpers.AddLabeled(mcpClient, ViewHelpers.L("ArcMcpClientResult", "Result"), mcpClientDisplay);

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcMcpServer", "MCP server"),
            "",
            mcpServer,
            ArcIcons.Server));
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcMcpClient", "MCP client"),
            "",
            mcpClient,
            ArcIcons.Globe));

        return ViewHelpers.Section(
            ViewHelpers.L("ArcMcpSection", "MCP (HTTP)"),
            ViewHelpers.L("ArcMcpSection", "MCP server and client over HTTP"),
            stack,
            ArcIcons.Globe);
    }

    private Node Check(string key, string fallback, bool value, Action<bool> changed)
    {
        var box = new CheckBox { DefaultIsChecked = value };
        box.IsCheckedChanged = v => Update(() => changed(v ?? false));
        // 标签放进 CheckBox.Children（label part）：指示器与文字同属点击区域，点文字也能切换；
        // 标签留在外面时只有小方块可点，且不匹配 aw-checkbox 的 label 样式。
        box.Children = new NodeList { new Span(ViewHelpers.L(key, fallback)) };
        return box;
    }

    private void Update(Action action)
    {
        Edit(() =>
        {
            action();
            Global.setting.Save();
        });
        _state = CaptureState();
    }

    /// <summary>仅记录本页渲染的 MCP 设置字段，过滤其它页保存配置带来的无关刷新。</summary>
    private static string CaptureState()
    {
        var s = Global.setting;
        return string.Join("|", s.mcpEnabled, s.mcpHost, s.mcpPort, s.mcpClientUrl);
    }

    private void Edit(Action action)
    {
        _selfEditing = true;
        try { action(); }
        finally { _selfEditing = false; }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // 其他入口改动 MCP 设置字段时刷新本页控件；自身编辑不重建，保留输入焦点。
        if (_selfEditing) return;
        var current = CaptureState();
        if (current == _state) return;
        _state = current;
        Refresh();
    }

    private void OnMcpServerStateChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private async Task ConnectMcpClientAsync(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            ShowMcpClientError(new ArgumentException(ViewHelpers.L("ArcMcpClientUrl", "Server endpoint URL")));
            return;
        }
        try
        {
            var session = await McpHttpClient.Shared.ConnectAsync(endpoint).ConfigureAwait(false);
            var tools = await McpHttpClient.Shared.ListToolsAsync(session).ConfigureAwait(false);
            _mcpTools = tools ?? Array.Empty<McpToolInfo>();
            _mcpSession = session;
            if (_mcpTools.Count > 0 && string.IsNullOrWhiteSpace(_mcpToolName))
                _mcpToolName = _mcpTools[0].Name;
            var summary = string.Join(", ", _mcpTools.Select(t => t.Name).Take(8));
            if (_mcpTools.Count > 8) summary += "...";
            _mcpClientDisplay = string.Format(
                ViewHelpers.L("ArcMcpClientConnected", "Connected, {0} tools: {1}"),
                _mcpTools.Count, summary);
            DeviceState.Shared.Add(_mcpClientDisplay);
            Refresh();
        }
        catch (Exception ex)
        {
            ShowMcpClientError(ex);
        }
    }

    private async Task CallMcpToolAsync()
    {
        var session = _mcpSession;
        if (session is null)
        {
            ShowMcpClientError(new InvalidOperationException(
                ViewHelpers.L("ArcMcpClientConnect", "Connect & list tools")));
            return;
        }
        var name = _mcpToolName.Trim();
        if (name.Length == 0)
        {
            ShowMcpClientError(new ArgumentException(ViewHelpers.L("ArcMcpClientToolName", "Tool name")));
            return;
        }
        try
        {
            var arguments = string.IsNullOrWhiteSpace(_mcpArguments) ? "{}" : _mcpArguments;
            var result = await McpHttpClient.Shared.CallToolAsync(session, name, arguments).ConfigureAwait(false);
            _mcpClientDisplay = result ?? "";
            Refresh();
        }
        catch (Exception ex)
        {
            ShowMcpClientError(ex);
        }
    }

    private void ShowMcpClientError(Exception ex)
    {
        _mcpClientDisplay = string.Format(
            ViewHelpers.L("ArcMcpClientFailed", "MCP client failed: {0}"), ex.Message);
        DeviceState.Shared.Add(_mcpClientDisplay);
        Refresh();
    }
}
