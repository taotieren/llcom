using AwA.Arc;
using AwAUI;
using AwAUI.Controls;
using AwAUI.UI;
using LibUsbDotNet.Main;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class UsbPage : Component
{
    private readonly UsbChannel _usb = UsbChannel.Shared;
    // 实例字段保存接收桥接处理器，卸载时精确退订，避免多次切页重复订阅。
    private readonly EventHandler<UsbDataEventArgs> _bridgeHandler = UsbTrafficBridge.OnDataReceived;

    public UsbPage()
    {
        // 订阅共享通道的接收事件，把 USB 收到的数据桥接到主数据区（对齐旧 UI WinUSBPage 的 ShowDataRaw）。
        // 发送方向由发送按钮现有的 Logger.ShowData(data, true) 负责，此处不再重复显示。
        UsbTrafficBridge.Wire(_usb, _bridgeHandler);
    }

    private IReadOnlyList<UsbDeviceDescriptor> _devices = Array.Empty<UsbDeviceDescriptor>();
    private UsbDeviceDescriptor? _selected;
    private ReadEndpointID _readEndpoint;
    private WriteEndpointID _writeEndpoint;
    private string _payload = "";
    private bool _hex;
    private bool _enumerated;

    // 对齐旧 UI WinUSBPage.xaml.cs:127-153：进入页面即枚举设备（只做一次，避免重复打开 USB 设备）。
    protected override void OnMount()
    {
        _usb.StatusChanged += OnUsbStatusChanged;
        if (!_enumerated && !_usb.IsConnected)
            EnumerateDevices();
    }

    protected override void OnUnmount()
    {
        _usb.StatusChanged -= OnUsbStatusChanged;
        UsbTrafficBridge.Unwire(_usb, _bridgeHandler);
    }

    private void EnumerateDevices()
    {
        _enumerated = true;
        _devices = _usb.ListDevices();
        SelectDevice(_devices.Count > 0 ? 0 : -1);
    }

    // UsbChannel 的断开发生在后台线程，状态变化时必须刷新页面以恢复下拉框可用性。
    private void OnUsbStatusChanged(object? sender, string status)
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Invalidate();
        else
            dispatcher.Post(Invalidate);
    }

    protected override Node Build()
    {
        // 对齐旧 UI WinUSBPage.xaml:35-73：连接后禁用设备/端点下拉与刷新/连接按钮，断开后恢复。
        var connected = _usb.IsConnected;
        var actions = ViewHelpers.Row();
        actions.Style = "flex-wrap:wrap;";
        var refreshButton = ViewHelpers.ActionButton(ViewHelpers.L("ArcRefresh", "Refresh"), () =>
        {
            EnumerateDevices();
            Invalidate();
        }, ButtonVariant.Secondary);
        refreshButton.Disabled = connected;
        actions.Children!.Add(refreshButton);
        // 对齐旧 UI WinUSBPage.xaml.cs:169-171,214-215,337-353：端点下拉由所选设备的
        // RecvEP/SendEP 生成，连接前必须确认 _readEndpoint/_writeEndpoint 均属于该设备。
        var endpointsValid = HasValidEndpoints();
        var connectButton = ViewHelpers.ActionButton(ViewHelpers.L("ArcConnect", "Connect"), () =>
        {
            if (!endpointsValid)
            {
                DeviceState.Shared.Add(ViewHelpers.StatusText("USB connect error: endpoint does not belong to selected device"));
                Invalidate();
                return;
            }
            try
            {
                _usb.Connect(_selected!, _readEndpoint, _writeEndpoint);
            }
            catch (Exception ex)
            {
                DeviceState.Shared.Add(ViewHelpers.StatusText($"USB connect error: {ex.Message}"));
            }
            Invalidate();
        }, ButtonVariant.Primary);
        connectButton.Disabled = connected || !endpointsValid;
        actions.Children!.Add(connectButton);
        var disconnectButton = ViewHelpers.ActionButton(ViewHelpers.L("ArcDisconnect", "Disconnect"), () =>
        {
            _usb.Disconnect();
            Invalidate();
        }, ButtonVariant.Danger);
        disconnectButton.Disabled = !connected;
        actions.Children!.Add(disconnectButton);
        // 对齐旧 UI WinUSBPage.xaml.cs:327-335：未连接时点击发送不做任何入队/显示，
        // 否则 UsbChannel.Send 会静默缓存到已断开的队列并伪报“USB queued N bytes”与 TX 条目。
        var sendButton = ViewHelpers.ActionButton(ViewHelpers.L("ArcSendAction", "Send"), () =>
        {
            if (!_usb.IsConnected)
            {
                DeviceState.Shared.Add(ViewHelpers.StatusText("USB send error: not connected"));
                Invalidate();
                return;
            }
            try
            {
                var data = _hex ? HexCodec.Parse(_payload) : Global.GetEncoding().GetBytes(_payload);
                _usb.Send(data);
                DeviceState.Shared.Add(string.Format(ViewHelpers.L("ArcStatusUsbQueued", "USB queued {0} bytes"), data.Length));
                Logger.ShowData(data, true);
            }
            catch (Exception ex)
            {
                DeviceState.Shared.Add(ViewHelpers.StatusText($"USB send error: {ex.Message}"));
            }
            Invalidate();
        }, ButtonVariant.Secondary);
        sendButton.Disabled = !connected;
        actions.Children!.Add(sendButton);

        var device = new ComboBox
        {
            ItemsSource = _devices,
            ItemText = item => item?.ToString() ?? "",
            DefaultSelectedIndex = _devices.Count > 0 ? 0 : -1,
            IsEnabled = !connected,
            Disabled = connected,
        };
        device.SelectedIndexChanged = SelectDevice;

        var receiveEndpoints = _selected?.ReceiveEndpoints ?? new List<(ReadEndpointID, int)>();
        var read = new ComboBox
        {
            ItemsSource = receiveEndpoints.Select(e => e.Id).ToArray(),
            ItemText = item => item?.ToString() ?? "",
            DefaultSelectedIndex = receiveEndpoints.Count > 0 ? 0 : -1,
            IsEnabled = !connected,
            Disabled = connected,
        };
        read.SelectedIndexChanged = index =>
        {
            var endpoints = _selected?.ReceiveEndpoints ?? new List<(ReadEndpointID, int)>();
            _readEndpoint = index >= 0 && index < endpoints.Count ? endpoints[index].Id : default;
        };

        var sendEndpoints = _selected?.SendEndpoints ?? new List<(WriteEndpointID, int)>();
        var write = new ComboBox
        {
            ItemsSource = sendEndpoints.Select(e => e.Id).ToArray(),
            ItemText = item => item?.ToString() ?? "",
            DefaultSelectedIndex = sendEndpoints.Count > 0 ? 0 : -1,
            IsEnabled = !connected,
            Disabled = connected,
        };
        write.SelectedIndexChanged = index =>
        {
            var endpoints = _selected?.SendEndpoints ?? new List<(WriteEndpointID, int)>();
            _writeEndpoint = index >= 0 && index < endpoints.Count ? endpoints[index].Id : default;
        };

        var connection = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcDevice", "Device"), device);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcInEndpoint", "IN endpoint"), read);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcOutEndpoint", "OUT endpoint"), write);
        connection.Children!.Add(actions);

        var payload = new TextBox
        {
            Text = _payload,
            Watermark = ViewHelpers.L("ArcPayload", "USB payload"),
            AcceptsReturn = true,
            Style = "min-width:0; width:100%; height:90px; --aw-textarea-height:90px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };
        payload.TextChanged = text => _payload = text;

        var hex = new CheckBox { DefaultIsChecked = _hex };
        hex.IsCheckedChanged = value => _hex = value ?? false;
        // 标签放进 CheckBox.Children（AwAUI 渲染为 label part），点文字即可切换开关；
        // 标签留在外面时只有小方块可点，且复选框本身没有可读标签。
        hex.Children = new NodeList { new Span(ViewHelpers.L("ArcHexSend", "Hex payload")) { Style = "font-size:12px;" } };

        var transmit = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(transmit, ViewHelpers.L("ArcPayload", "Payload"), payload);
        transmit.Children!.Add(hex);

        var status = ViewHelpers.Column(4);
        status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(_usb.Status)));
        var yesNo = connected ? ViewHelpers.L("ArcYes", "Yes") : ViewHelpers.L("ArcNo", "No");
        status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText($"Connected: {yesNo}")));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcStatus", "Status"), ViewHelpers.L("ArcStatus", "Device connection state"), status, ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcConnection", "Connection"), ViewHelpers.L("ArcConnection", "Device and bulk endpoints"), connection, ArcIcons.Cpu));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcTransmit", "Transmit"), ViewHelpers.L("ArcOptions", "Payload options"), transmit, ArcIcons.Send));
        return ViewHelpers.Section(ViewHelpers.L("ArcUsb", "USB"), ViewHelpers.L("ArcUsbDesc", "Vendor-specific bulk endpoint communication"), stack, ArcIcons.Cpu);
    }

    private void SelectDevice(int index)
    {
        if (index < 0 || index >= _devices.Count)
        {
            _selected = null;
            _readEndpoint = default;
            _writeEndpoint = default;
            return;
        }

        _selected = _devices[index];
        // 切换设备时重置端点，避免沿用上一台设备的端点值（默认 0 为无效端点）。
        _readEndpoint = _selected.ReceiveEndpoints.Count > 0 ? _selected.ReceiveEndpoints[0].Id : default;
        _writeEndpoint = _selected.SendEndpoints.Count > 0 ? _selected.SendEndpoints[0].Id : default;
    }

    private bool HasValidEndpoints() =>
        _selected != null
        && _selected.ReceiveEndpoints.Any(e => e.Id == _readEndpoint)
        && _selected.SendEndpoints.Any(e => e.Id == _writeEndpoint);
}

/// <summary>
/// 把 UsbChannel.DataReceived 的接收数据桥接到 Logger，使主数据区显示时间、方向、文本/HEX。
/// 语义对齐旧 UI WinUSBPage.ShowData：USB 接收数据通过带标题的 Raw 条目呈现，绿色表示接收方向。
/// 发送方向刻意不在此处转发：UsbPage 发送按钮已有 Logger.ShowData(data, true)，
/// 且 QuickSendReceiveScriptService 依赖 DataShowPara{send:true} 恢复接收脚本，避免重复显示与回归。
/// </summary>
public static class UsbTrafficBridge
{
    private static readonly EventHandler<UsbDataEventArgs> DefaultHandler = OnDataReceived;

    /// <summary>订阅接收桥接；页面应传入实例保存的处理器以便在 OnUnmount 精确退订。</summary>
    public static void Wire(UsbChannel channel, EventHandler<UsbDataEventArgs>? handler = null)
    {
        if (channel is null) return;
        channel.DataReceived += handler ?? DefaultHandler;
    }

    public static void Unwire(UsbChannel channel, EventHandler<UsbDataEventArgs>? handler = null)
    {
        if (channel is null) return;
        channel.DataReceived -= handler ?? DefaultHandler;
    }

    internal static void OnDataReceived(object? sender, UsbDataEventArgs args)
    {
        // 只转发接收数据；发送方向由发送按钮显示，避免重复。
        if (args is null || args.Sent) return;
        var data = args.Data ?? Array.Empty<byte>();
        Logger.ShowRawData($"USB RX ({data.Length} bytes)", data, false);
    }
}
