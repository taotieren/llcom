using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 迁移旧 UI llcom/Pages/tcpTest.xaml 的公网 TCP/UDP/TLS 服务器功能：
/// 六个建服按钮、公网地址显示、客户端列表、踢出、发送与状态提示。
/// </summary>
public sealed class NetLabPage : Component
{
    private readonly NetLabChannel _channel = NetLabChannel.Shared;
    private string _payload = Global.setting.dataToSend;
    private bool _hex;
    private string _selectedClient = "";
    private string _status = "";

    public NetLabPage()
    {
        _status = _channel.Status;
    }

    protected override void OnMount()
    {
        _channel.StateChanged += OnChannelChanged;
        _channel.StatusChanged += OnChannelStatusChanged;
    }

    protected override void OnUnmount()
    {
        _channel.StateChanged -= OnChannelChanged;
        _channel.StatusChanged -= OnChannelStatusChanged;
    }

    protected override Node Build()
    {
        _status = _channel.Status;
        var clients = _channel.Clients;
        if (clients.Count == 0)
            _selectedClient = "";
        else if (!clients.Contains(_selectedClient))
            _selectedClient = clients[0];

        var createButtons = ViewHelpers.Row(6);
        createButtons.Style = "flex-wrap:wrap;";
        foreach (var option in NetLabServerOptions.All)
        {
            createButtons.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L(option.LabelKey, option.LabelFallback),
                () => _ = _channel.ConnectAsync(option.Kind),
                ButtonVariant.Secondary));
        }

        var address = new TextBox
        {
            Text = _channel.Address,
            IsReadOnly = true,
            Watermark = ViewHelpers.L("ArcIpv4Primary", "IPv4 / Primary"),
            Style = "flex:1; min-width:160px;",
        };
        var addressV6 = new TextBox
        {
            Text = _channel.AddressV6,
            IsReadOnly = true,
            Watermark = "IPv6",
            Style = "flex:1; min-width:160px;",
        };
        var addresses = ViewHelpers.Column(6);
        addresses.Children!.Add(address);
        addresses.Children!.Add(addressV6);

        var connectionActions = ViewHelpers.Row(6);
        connectionActions.Style = "flex-wrap:wrap; align-items:center;";
        connectionActions.Children!.Add(addresses);
        connectionActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("DisconnectButton", "Disconnect"),
            () => _ = _channel.DisconnectAsync(),
            ButtonVariant.Danger));

        var payload = new TextBox
        {
            Text = _payload,
            Watermark = ViewHelpers.L("ArcPayload", "Payload"),
            AcceptsReturn = true,
            Style = "min-width:0; width:100%; height:90px; --aw-textarea-height:90px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };
        payload.TextChanged = text => _payload = text;
        var hex = new CheckBox { DefaultIsChecked = _hex };
        hex.IsCheckedChanged = value => _hex = value ?? false;
        var hexRow = ViewHelpers.Row(6);
        hexRow.Children!.Add(hex);
        hexRow.Children!.Add(new Span(ViewHelpers.L("ArcHexSend", "Hex payload"))
        {
            Style = "font-size:12px;",
        });

        var selectedIndex = clients.Count == 0 ? -1 : Math.Max(0, clients.ToList().IndexOf(_selectedClient));
        var clientList = new ComboBox
        {
            ItemsSource = clients.ToArray(),
            DefaultSelectedIndex = selectedIndex,
            Style = "min-width:140px;",
        };
        clientList.SelectedIndexChanged = index =>
        {
            var current = _channel.Clients;
            _selectedClient = index >= 0 && index < current.Count ? current[index] : "";
        };

        var sendActions = ViewHelpers.Row(6);
        sendActions.Style = "flex-wrap:wrap;";
        sendActions.Children!.Add(clientList);
        sendActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("KickClientButton", "Kick Client"),
            () => _channel.KickClient(_selectedClient),
            ButtonVariant.Danger));
        sendActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("NetSendDataButton", "Send"),
            () => _channel.Send(_payload, _hex, _selectedClient),
            ButtonVariant.Primary));

        var status = ViewHelpers.Column(4);
        status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(_status)));
        status.Children!.Add(ViewHelpers.Text(string.Format(
            ViewHelpers.L("ArcNetLabInfo", "Lua channel: {0} | Heartbeat: {1}s"),
            NetLabProtocol.ChannelName,
            NetLabProtocol.HeartbeatMilliseconds / 1000)));

        var server = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(server, ViewHelpers.L("ArcServer", "Server"), createButtons);
        server.Children!.Add(connectionActions);

        var transmit = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(transmit, ViewHelpers.L("ToSendDataTextBlock", "Data to send"), payload);
        transmit.Children!.Add(hexRow);
        transmit.Children!.Add(sendActions);

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcStatus", "Status"),
            ViewHelpers.L("ArcStatus", "Channel state and recent events"),
            status,
            ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcServer", "Server"),
            ViewHelpers.L("ArcConnection", "Public TCP/UDP/TLS relay"),
            server,
            ArcIcons.Globe));
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcTransmit", "Transmit"),
            ViewHelpers.L("ArcOptions", "Payload and client"),
            transmit,
            ArcIcons.Send));

        return ViewHelpers.Section(
            ViewHelpers.L("ArcNetLab", "NetLab"),
            ViewHelpers.L("ArcNetLabDesc", "Public TCP/UDP/TLS server relay"),
            stack,
            ArcIcons.Globe);
    }

    private void OnChannelStatusChanged(object? sender, string status) => OnChannelChanged(sender, EventArgs.Empty);

    private void OnChannelChanged(object? sender, EventArgs e)
    {
        _status = _channel.Status;
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }
}
