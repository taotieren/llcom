using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Threading;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class SerialPage : Component
{
    private string _result = "";

    protected override void OnMount()
    {
        SerialConnectionService.Shared.Changed += OnSerialChanged;
        SerialConnectionService.Shared.RefreshPorts();
    }

    protected override void OnUnmount()
    {
        SerialConnectionService.Shared.Changed -= OnSerialChanged;
    }

    protected override Node Build()
    {
        var serial = SerialConnectionService.Shared;

        // 与 StatusBar 对齐：保留 serial.Ports 的裸名顺序，仅映射 DisplayName 显示；
        // 选中项按 Name 匹配 SelectedPort，SelectPort 只传 Name。
        var portItems = SerialPortCatalog.DescribePorts(serial.Ports);
        var portIndex = Array.FindIndex(portItems, p => p.Name == serial.SelectedPort);
        if (portIndex < 0) portIndex = 0;

        var isOpen = serial.IsOpen;
        var port = new ComboBox
        {
            ItemsSource = portItems,
            ItemText = value => value is SerialPortInfo info ? info.DisplayName : value?.ToString() ?? "",
            DefaultSelectedIndex = portIndex,
            IsEnabled = !isOpen,
            Disabled = isOpen,
        };
        port.SelectedIndexChanged = index =>
        {
            if (isOpen || serial.IsOpen) return;
            if (index >= 0 && index < portItems.Length)
                serial.SelectPort(portItems[index].Name);
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(
            serial.IsOpen ? ViewHelpers.L("ArcClosePort", "Close serial port") : ViewHelpers.L("ArcOpenPort", "Open serial port"),
            TogglePort,
            serial.IsOpen ? ButtonVariant.Danger : ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcRefresh", "Refresh"), () =>
        {
            _result = "";
            serial.RefreshPorts();
        }, ButtonVariant.Secondary));

        var settings = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(settings, ViewHelpers.L("ArcSerialPort", "Serial port"), port);
        settings.Children!.Add(actions);
        if (!string.IsNullOrWhiteSpace(_result))
            settings.Children!.Add(new Span(ViewHelpers.StatusText(_result))
            {
                Style = "color:var(--arc-danger);",
            });
        settings.Children!.Add(ViewHelpers.Text(ViewHelpers.L(
            "ArcSerialMonitorHint",
            "旧版串口监听仅支持 Windows/x86 原生插件；跨平台请使用本页查看收发数据并开启自动重连。" +
            " Legacy serial monitor needs a Windows/x86 native plugin; use this page with auto reconnect instead.")));

        var metrics = ViewHelpers.Row(12);
        metrics.Children!.Add(Metric(ViewHelpers.L("ArcStatus", "Status"), ViewHelpers.StatusText(serial.Status)));
        metrics.Children!.Add(Metric(ViewHelpers.L("ArcSerialPort", "Serial port"), serial.Ports.Length.ToString()));
        metrics.Children!.Add(Metric(ViewHelpers.L("ArcReceived", "Received"),
            string.Format(ViewHelpers.L("ArcBytes", "{0} bytes"), Global.setting.ReceivedCount)));
        metrics.Children!.Add(Metric(ViewHelpers.L("ArcSent", "Sent"),
            string.Format(ViewHelpers.L("ArcBytes", "{0} bytes"), Global.setting.SentCount)));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(metrics);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcConnection", "Connection"), ViewHelpers.L("ArcConnection", "Select a port and connect"), settings, ArcIcons.Link));

        return ViewHelpers.Section(ViewHelpers.L("ArcSerial", "Serial"), ViewHelpers.L("ArcSerialDesc", "Port connection and traffic counters"), stack, ArcIcons.Link);
    }

    /// <summary>
    /// 打开/关闭串口并在失败时把真实错误显示在 SerialPage 本页：
    /// SerialConnectionService 只把失败原因写入 DeviceState.Shared.Entries，
    /// 而Entries仅由 Lua/网络/MQTT 页渲染，串口页自身此前看不到任何失败反馈。
    /// </summary>
    private void TogglePort()
    {
        var serial = SerialConnectionService.Shared;
        var wasOpen = serial.IsOpen;
        _result = "";
        if (wasOpen) serial.Disconnect();
        else serial.Connect();

        if (serial.IsOpen == wasOpen)
            _result = DeviceState.Shared.Entries.FirstOrDefault()
                ?? ViewHelpers.L("ErrorOpenPort", "Serial port open failed!");
        Invalidate();
    }

    private void OnSerialChanged(object? sender, EventArgs e)
    {
        if (SerialConnectionService.Shared.IsOpen) _result = "";
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private static Node Metric(string label, string value)
    {
        var box = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; gap:4px; padding:12px; min-width:140px; background:var(--arc-surface); border:1px solid var(--arc-border); border-radius:10px;",
        };
        box.Children!.Add(ViewHelpers.Text(label));
        box.Children!.Add(new Span(value) { Style = "font-size:18px; font-weight:600;" });
        return box;
    }
}
