using System.Globalization;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Threading;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 常驻底部状态栏，顺序与旧 UI 对齐：
/// 刷新串口 / 串口 / 波特率（含自定义入口） / 状态 / 已发送(+单独清零) / 已接收(+单独清零)。
/// 连接按钮只保留在左下发送操作区；语言切换按钮始终固定在最右且保持可用。
/// </summary>
public sealed class StatusBar : Component
{
    private static readonly int[] StandardBaudRates =
    {
        110, 330, 600, 1200, 2400, 4800, 9600, 14400, 19200, 38400,
        56000, 57600, 115200, 128000, 230400, 256000, 460800, 500000,
        512000, 600000, 750000, 921600, 1000000, 1500000, 2000000, 3000000,
    };

    private bool _customBaudVisible;
    private string _customBaudText = "";
    private string _state = "";

    protected override void OnMount()
    {
        DeviceState.Shared.Changed += OnStateChanged;
        SerialConnectionService.Shared.Changed += OnStateChanged;
        LanguageService.Instance.Changed += OnStateChanged;
        Llcom.Arc.Models.Settings.Changed += OnSettingsChanged;
        Llcom.Arc.Models.Settings.CountersChanged += OnStateChanged;
        SerialConnectionService.Shared.RefreshPorts();
    }

    protected override void OnUnmount()
    {
        DeviceState.Shared.Changed -= OnStateChanged;
        SerialConnectionService.Shared.Changed -= OnStateChanged;
        LanguageService.Instance.Changed -= OnStateChanged;
        Llcom.Arc.Models.Settings.Changed -= OnSettingsChanged;
        Llcom.Arc.Models.Settings.CountersChanged -= OnStateChanged;
    }

    protected override Node Build()
    {
        _state = CaptureState();
        var serial = SerialConnectionService.Shared;
        var otherLabel = ViewHelpers.L("OtherRate", "Custom");

        var baudValues = StandardBaudRates.Contains(Global.setting.baudRate)
            ? StandardBaudRates
            : StandardBaudRates.Append(Global.setting.baudRate).ToArray();
        var baudItems = baudValues
            .Select(v => v.ToString(CultureInfo.InvariantCulture))
            .Append(otherLabel)
            .ToArray();

        // 保留 serial.Ports 的原始顺序（裸 COM 名），仅映射显示文本；
        // 选中项按 Name 匹配 serial.SelectedPort，SelectPort 也只传 Name。
        var portItems = SerialPortCatalog.DescribePorts(serial.Ports);
        var portIndex = Array.FindIndex(portItems, p => p.Name == serial.SelectedPort);
        if (portIndex < 0) portIndex = 0;

        // 旧 UI MainWindow.xaml.cs:673 串口打开时禁用端口下拉与刷新，避免选中项与实际端口错位；
        // 关闭后由 SerialConnectionService.Shared.Changed 触发重建恢复可用。
        var isOpen = serial.IsOpen;
        var port = new ComboBox
        {
            ItemsSource = portItems,
            ItemText = value => value is SerialPortInfo info ? info.DisplayName : value?.ToString() ?? "",
            DefaultSelectedIndex = portIndex,
            IsEnabled = !isOpen,
            Disabled = isOpen,
            Style = "min-width:160px;",
        };
        port.SelectedIndexChanged = index =>
        {
            if (isOpen || serial.IsOpen) return;
            if (index >= 0 && index < portItems.Length)
                serial.SelectPort(portItems[index].Name);
        };

        // 自定义波特率原地替换 ComboBox：宽度相当，单行不溢出，语言按钮不被挤出。
        Node baudControl;
        if (_customBaudVisible)
        {
            var input = new TextBox
            {
                Text = _customBaudText,
                Watermark = "115200",
                Style = "width:78px;",
            };
            input.TextChanged = text => _customBaudText = text;

            var apply = ViewHelpers.ActionButton(
                ViewHelpers.L("InputDialogConfirm", "OK"),
                () =>
                {
                    if (!StatusCounterService.TryParseBaudRate(_customBaudText, out var value))
                    {
                        // 非法输入只提示，不修改 setting.baudRate，也不触碰端口。
                        DeviceState.Shared.Add(ViewHelpers.L("OtherRateFail", "Invalid baud rate"));
                        return;
                    }

                    // 串口已打开时立即热更新 SerialPort.BaudRate（绝不修改 PortName）；
                    // 未打开时只写配置并保存。失败时提示并保持配置与串口一致。
                    if (!Global.uart.TryApplyBaudRate(value, out var message))
                    {
                        DeviceState.Shared.Add(message);
                        return;
                    }

                    _customBaudVisible = false;
                    _customBaudText = value.ToString(CultureInfo.InvariantCulture);
                    DeviceState.Shared.Add($"{otherLabel}: {value}");
                    Invalidate();
                },
                ButtonVariant.Ghost);

            var cancel = ViewHelpers.ActionButton("×", () =>
            {
                _customBaudVisible = false;
                _customBaudText = "";
                Invalidate();
            }, ButtonVariant.Ghost);

            var group = new Div
            {
                Children = new NodeList(),
                Style = "display:flex; align-items:center; gap:4px;",
            };
            group.Children!.Add(input);
            group.Children!.Add(apply);
            group.Children!.Add(cancel);
            baudControl = group;
        }
        else
        {
            var baud = new ComboBox
            {
                ItemsSource = baudItems,
                DefaultSelectedIndex = Array.IndexOf(baudValues, Global.setting.baudRate),
                Style = "min-width:100px;",
            };
            baud.SelectedIndexChanged = index =>
            {
                if (index < 0 || index >= baudItems.Length) return;
                if (index == baudItems.Length - 1)
                {
                    // 旧 UI 的“自定义/其它波特率”入口：选中后展开内联输入框。
                    _customBaudVisible = true;
                    _customBaudText = Global.setting.baudRate.ToString(CultureInfo.InvariantCulture);
                    Invalidate();
                    return;
                }

                if (!Global.uart.TryApplyBaudRate(baudValues[index], out var message))
                    DeviceState.Shared.Add(message);
                Invalidate();
            };
            baudControl = baud;
        }

        var refresh = ViewHelpers.ActionButton(
            ViewHelpers.L("RefreshPortButton", "Refresh ports"),
            () =>
            {
                if (serial.IsOpen) return;
                serial.RefreshPorts();
            },
            ButtonVariant.Ghost);
        refresh.Disabled = isOpen;

        // 对齐旧 UI llcom/languages/zh-CN.xaml:27 ClearCountTip 的清零计数提示。
        var clearTip = ViewHelpers.L("ClearCountTip", "点击清零此计数");

        var clearSent = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcClearSent", "Clear TX"),
            () =>
            {
                // 旧 UI 右键 sentCountTextBlock：只清 SentCount；Save 广播并落盘，使其他订阅者同步。
                StatusCounterService.ClearSent(Global.setting);
                Global.setting.Save();
                Invalidate();
            },
            ButtonVariant.Ghost);

        var clearReceived = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcClearReceived", "Clear RX"),
            () =>
            {
                // 旧 UI 右键 receivedCountTextBlock：只清 ReceivedCount；Save 广播并落盘，使其他订阅者同步。
                StatusCounterService.ClearReceived(Global.setting);
                Global.setting.Save();
                Invalidate();
            },
            ButtonVariant.Ghost);

        var language = ViewHelpers.ActionButton(
            LanguageService.Instance.Culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "中文" : "EN",
            () => LanguageService.Instance.Load(
                LanguageService.Instance.Culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    ? "en-US"
                    : "zh-CN"),
            ButtonVariant.Ghost);

        var bar = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; gap:8px; padding:8px 14px; border-top:1px solid var(--arc-border); background:var(--arc-surface); flex-wrap:wrap;",
        };

        bar.Children!.Add(refresh);
        bar.Children!.Add(new Span(ViewHelpers.L("ShowPorts", "Serial ports:")) { Style = "font-size:12px;" });
        bar.Children!.Add(port);
        bar.Children!.Add(new Span(ViewHelpers.L("ShowBaudRate", "Baud rate:")) { Style = "font-size:12px;" });
        bar.Children!.Add(baudControl);
        bar.Children!.Add(new Span(ViewHelpers.L("ShowStatus", "Status:")) { Style = "font-size:12px;" });
        bar.Children!.Add(CreateBadge(ViewHelpers.StatusText(serial.Status), serial.IsOpen ? BadgeVariant.Success : BadgeVariant.Warning));
        bar.Children!.Add(new Span(ViewHelpers.L("SentCount", "Data sent:")) { Style = "font-size:12px;" });
        bar.Children!.Add(CreateBadge(Global.setting.SentCount.ToString(CultureInfo.InvariantCulture), BadgeVariant.Secondary));
        bar.Children!.Add(WrapTip(clearSent, clearTip));
        bar.Children!.Add(new Span(ViewHelpers.L("ReceivedCount", "Data received:")) { Style = "font-size:12px;" });
        bar.Children!.Add(CreateBadge(Global.setting.ReceivedCount.ToString(CultureInfo.InvariantCulture), BadgeVariant.Secondary));
        bar.Children!.Add(WrapTip(clearReceived, clearTip));
        bar.Children!.Add(new Div
        {
            Children = new NodeList { language },
            Style = "flex-shrink:0; margin-left:auto;",
        });
        return bar;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var current = CaptureState();
        if (current == _state) return;
        _state = current;
        OnStateChanged(sender, e);
    }

    private static string CaptureState() =>
        string.Join("|", Global.setting.baudRate, Global.setting.SentCount, Global.setting.ReceivedCount);

    private static Badge CreateBadge(string text, BadgeVariant variant)
    {
        var badge = new Badge { Children = new NodeList(), Variant = variant };
        badge.Children!.Add(new Span(text));
        return badge;
    }

    /// <summary>
    /// ToolTip 仅接受内置元素（button/input/div/span/text/img）作为唯一子级，
    /// 因此用内置 Div 承载 AwA.Arc.Button 组件。
    /// </summary>
    private static ToolTip WrapTip(Node button, string tip) => new()
    {
        Children = new NodeList
        {
            new Div
            {
                Children = new NodeList { button },
                Style = "display:inline-flex; flex-shrink:0;",
            },
        },
        Content = tip,
    };
}
