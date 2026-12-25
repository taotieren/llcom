using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class SendPage : Component
{
    private string _message = Global.setting.dataToSend;
    private bool _hex = Global.setting.hexSend;
    private bool _extraEnter = Global.setting.extraEnter;
    private string _result = "";
    private bool _selfEditing;

    protected override void OnMount()
    {
        SendActionService.SendRequested += OnSendRequested;
        SerialConnectionService.Shared.Changed += OnSerialChanged;
        Settings.Changed += OnSettingsChanged;
    }

    protected override void OnUnmount()
    {
        SendActionService.SendRequested -= OnSendRequested;
        SerialConnectionService.Shared.Changed -= OnSerialChanged;
        Settings.Changed -= OnSettingsChanged;
    }

    protected override Node Build()
    {
        // 对齐旧 WPF UI llcom/View/MainWindow.xaml:103-123 toSendDataTextBox：
        // 独立全宽多行输入框（Height=50、VerticalContentAlignment="Top"、AcceptsReturn、VerticalScrollBarVisibility="Auto"），
        // 不与按钮挤在同一 flex-wrap 行；AwAUI.Controls.TextBox 无垂直内容对齐属性，
        // 故用 align-items:flex-start + padding-top 实现顶部对齐。
        // AcceptsReturn 会触发 Fluent 主题 data-multiline 的 --aw-textarea-height（默认 80px/紧凑 64px），
        // 同步覆写为 50px 并加 overflow:auto，避免内部输入区撑破外壳，多行文本仍可滚动。
        var input = new TextBox
        {
            Text = _message,
            Watermark = ViewHelpers.L("ArcSendHint", "Enter / Ctrl+Enter to send"),
            AcceptsReturn = true,
            Style = "flex:1; min-width:0; width:100%; height:50px; --aw-textarea-height:50px; overflow:auto; font-family:monospace; align-self:stretch; align-items:flex-start; padding-top:6px;",
        };
        input.TextChanged = text =>
        {
            _message = text;
            Edit(() =>
            {
                Global.setting.dataToSend = text;
                // 旧 Model/Settings.cs 的 setter 自动 Save()；此处手工补 Save 保证输入即时落盘。
                Global.setting.Save();
            });
        };
        input.OnSubmit = _ => Send();

        var hex = new CheckBox { DefaultIsChecked = _hex };
        hex.IsCheckedChanged = value =>
            Edit(() =>
            {
                _hex = value ?? false;
                Global.setting.hexSend = _hex;
                Global.setting.Save();
            });
        // 标签放进 CheckBox.Children（label part），点文字与点小方块等价。
        hex.Children = new NodeList { new Span(ViewHelpers.L("ArcHex", "HEX")) };

        var extraEnter = new CheckBox { DefaultIsChecked = _extraEnter };
        extraEnter.IsCheckedChanged = value =>
            Edit(() =>
            {
                _extraEnter = value ?? false;
                Global.setting.extraEnter = _extraEnter;
                Global.setting.Save();
            });
        extraEnter.Children = new NodeList { new Span(ViewHelpers.L("ArcShortCrlf", "+CR")) };

        var send = ViewHelpers.ActionButton(
            ViewHelpers.L("SendDataButton", "Send"),
            Send,
            ButtonVariant.Primary);

        var toggle = ViewHelpers.ActionButton(
            SerialConnectionService.Shared.IsOpen
                ? ViewHelpers.L("ArcClosePort", "Close serial port")
                : ViewHelpers.L("ArcOpenPort", "Open serial port"),
            () => SerialConnectionService.Shared.Toggle(),
            SerialConnectionService.Shared.IsOpen ? ButtonVariant.Danger : ButtonVariant.Secondary);

        var clear = ViewHelpers.ActionButton(ViewHelpers.L("ClearLog", "Clear log"), () =>
        {
            // 旧 UI MainWindow.xaml.cs:730-733 清日志只清显示，计数由状态栏独立清零。
            DeviceState.Shared.Clear();
            Invalidate();
        }, ButtonVariant.Ghost);

        var more = ViewHelpers.ActionButton(
            ViewHelpers.L("MoreSettings", "More settings"),
            () => ToolNavigationService.OpenSettings(),
            ButtonVariant.Ghost);

        var left = ViewHelpers.Column(4);
        left.Children!.Add(toggle);
        left.Children!.Add(more);

        var options = ViewHelpers.Row(6);
        options.Children!.Add(hex);
        options.Children!.Add(extraEnter);

        // 第一行仅放输入框，占满整行；按钮/选项单独一行自行 wrap，避免宽度变化时输入框与按钮错位。
        var inputRow = new Div
        {
            Children = new NodeList { input },
            Style = "display:flex; width:100%; align-items:stretch;",
        };

        var actionsRow = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; gap:8px; flex-wrap:wrap;",
        };
        actionsRow.Children!.Add(left);
        actionsRow.Children!.Add(clear);
        actionsRow.Children!.Add(options);
        actionsRow.Children!.Add(send);

        var panel = new Div
        {
            Children = new NodeList(),
            // 外层带边框容器同时保留 flex-wrap:wrap，兼容既有布局断言；内部固定为输入框行 + 操作行两行。
            Style = "display:flex; flex-direction:column; flex-wrap:wrap; gap:8px; padding:8px; border:1px solid var(--arc-border); border-radius:10px; background:var(--arc-surface);",
        };
        panel.Children!.Add(inputRow);
        panel.Children!.Add(actionsRow);

        var status = ViewHelpers.Row(8);
        status.Style = "flex-wrap:wrap; align-items:center;";
        var resultText = NormalizeResult(_result);
        status.Children!.Add(new Span(string.IsNullOrWhiteSpace(resultText)
            ? ViewHelpers.L("ArcReady", "Ready")
            : resultText)
        {
            Style = "font-size:12px; color:var(--arc-text-secondary); flex:1 1 auto; min-width:0; word-break:break-word;",
        });
        status.Children!.Add(new Span(" ") { Style = "flex:1;" });
        status.Children!.Add(new Span(ViewHelpers.L("ArcSendHint", "Enter / Ctrl+Enter to send"))
        {
            Style = "font-size:12px; color:var(--arc-text-muted);",
        });

        var container = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; gap:4px; flex-shrink:0;",
        };
        container.Children!.Add(panel);
        container.Children!.Add(status);
        return container;
    }

    private const int MaxStatusLength = 300;

    /// <summary>
    /// 状态行错误文案规范化：CRLF/CR 统一为 LF、TAB 展开为固定空格并限制长度，
    /// 避免 Lua 发送脚本错误或发送失败文案中的 \r\n 与超长异常把右侧提示挤出。
    /// 仅影响显示；推送到 DeviceState.Shared 的日志仍保留原始错误文本。
    /// </summary>
    private static string NormalizeResult(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\t", "    ", StringComparison.Ordinal);
        return normalized.Length > MaxStatusLength
            ? normalized[..MaxStatusLength] + "..."
            : normalized;
    }

    private void OnSendRequested() => Send();

    private void OnSerialChanged(object? sender, EventArgs e)
    {
        var failedText = ViewHelpers.L("ErrorOpenPort", "Serial port open failed!");
        if (SerialConnectionService.Shared.PendingSends.State == PendingSendState.Failed)
            _result = failedText;
        else if (_result == failedText || _result == ViewHelpers.L("ArcOpeningPort", "Opening serial port..."))
            // 连接失败后重新发起发送或手动打开成功时，清掉过期的失败/连接中提示，避免状态行一直显示旧错误。
            _result = "";
        InvalidateOnUiThread();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // 其他入口（DataPage/SettingsPage）改动 hexSend/extraEnter 等字段时同步本页发送行为与复选框。
        // 仅关注字段变化时重建，避免其他页（如快捷发送逐字输入）保存配置时丢失本页输入焦点。
        if (_selfEditing) return;
        var hex = Global.setting.hexSend;
        var extraEnter = Global.setting.extraEnter;
        var message = Global.setting.dataToSend;
        if (hex == _hex && extraEnter == _extraEnter && string.Equals(message, _message, StringComparison.Ordinal))
            return;
        _hex = hex;
        _extraEnter = extraEnter;
        _message = message;
        InvalidateOnUiThread();
    }

    private void Edit(Action action)
    {
        _selfEditing = true;
        try { action(); }
        finally { _selfEditing = false; }
    }

    private void InvalidateOnUiThread()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private void Send()
    {
        // 对齐旧 UI MainWindow.xaml.cs:843-848 SendUartData_Executed：常规发送无条件恢复备份
        // 接收脚本，不依赖 Logger.DataShowTask 的 send 事件（showSend=false 时该事件被跳过）。
        // 快捷发送自身的临时脚本由 QuickSendReceiveScriptService.SuppressSendRestore 抑制恢复。
        QuickSendReceiveScriptService.Restore();
        byte[] raw;
        byte[] data;
        try
        {
            // HEX 发送入口容错清洗，对齐旧 UI Hex2Byte（过滤非 HEX、丢弃奇数尾位、不抛异常）。
            raw = _hex ? HexSendInput.Parse(_message) : Global.GetEncoding().GetBytes(_message);
            // 无条件执行发送脚本（含 default.lua）；脚本异常中止发送，不回退原文。
            data = SendConvertService.Convert(raw);
        }
        catch (LuaSendScriptException ex)
        {
            // 对齐旧 UI ErrorScript 提示：中止发送，状态行与日志均可见。
            _result = $"{ViewHelpers.L("ErrorScript", "Lua script for send data has error,please check:")}\r\n{ex.Message}";
            DeviceState.Shared.Add(_result);
            InvalidateOnUiThread();
            return;
        }
        catch (Exception ex)
        {
            _result = ViewHelpers.StatusText($"Error: {ex.Message}");
            DeviceState.Shared.Add(_result);
            InvalidateOnUiThread();
            return;
        }

        void Transmit()
        {
            try
            {
                Global.uart.SendData(data, raw);
                DeviceState.Shared.Add(string.Format(ViewHelpers.L("ArcStatusUartTxBytes", "UART TX {0} bytes"), data.Length));
                _result = string.Format(ViewHelpers.L("ArcStatusSentBytes", "Sent {0} bytes"), data.Length);
            }
            catch (Exception ex)
            {
                // 对齐旧 UI ErrorSendFail 提示。
                _result = $"{ViewHelpers.L("ErrorSendFail", "Serial port data send failed! Please check connection!")}\r\n{ex.Message}";
                DeviceState.Shared.Add(_result);
            }
            InvalidateOnUiThread();
        }

        _ = SerialConnectionService.Shared.SendWithAutoOpenAsync(Transmit);
        if (!Global.uart.IsOpen() && SerialConnectionService.Shared.PendingSends.HasPending)
            _result = ViewHelpers.L("ArcOpeningPort", "Opening serial port...");
        InvalidateOnUiThread();
    }
}
