using System.IO.Ports;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class SettingsPage : Component
{
    private static readonly int[] DataBits = { 5, 6, 7, 8 };
    private bool _selfEditing;
    private string _state = "";

    protected override void OnMount()
    {
        Settings.Changed += OnSettingsChanged;
    }

    protected override void OnUnmount()
    {
        Settings.Changed -= OnSettingsChanged;
    }

    /// <summary>
    /// 动态枚举全部可用编码（复用 Global 静态构造中已注册的 CodePagesEncodingProvider），
    /// 按 CodePage 升序排列，返回与显示标签一一对应的代码页数组。
    /// 语义对齐旧 UI SettingWindow.xaml.cs:192-204：显示 "[CodePage] Name"、值取 CodePage，
    /// 避免配置中保存了 1252/932/950 等代码页时被静默显示为 65001 并覆盖保存。
    /// </summary>
    public static (int[] Codes, string[] Labels) GetEncodingOptions()
    {
        // 幂等：RegisterProvider 对同一实例重复注册安全，确保脱离 Global 初始化也能枚举全部编码。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var infos = Encoding.GetEncodings().OrderBy(e => e.CodePage).ToArray();
        var codes = infos.Select(e => e.CodePage).ToArray();
        var labels = infos.Select(e => $"[{e.CodePage}] {e.Name}").ToArray();
        return (codes, labels);
    }

    /// <summary>当前平台可选的奇偶校验值及显示标签（Unix 收敛掉 termios 不支持的 Mark/Space）。</summary>
    public static (int[] Values, string[] Labels) GetParityOptions()
    {
        var values = Uart.SupportedParityValues;
        var labels = values.Select(v => v switch
        {
            (int)Parity.None => ViewHelpers.L("SettingParityNone", "None"),
            (int)Parity.Odd => ViewHelpers.L("SettingParityOdd", "Odd"),
            (int)Parity.Even => ViewHelpers.L("SettingParityEven", "Even"),
            (int)Parity.Mark => ViewHelpers.L("SettingParityMark", "Mark"),
            (int)Parity.Space => ViewHelpers.L("SettingParitySpace", "Space"),
            _ => v.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).ToArray();
        return (values, labels);
    }

    /// <summary>当前平台可选的停止位值及显示标签（Unix 收敛掉 termios 不支持的 1.5）。</summary>
    public static (int[] Values, string[] Labels) GetStopBitOptions()
    {
        var values = Uart.SupportedStopBitValues;
        var labels = values.Select(v => v == (int)StopBits.OnePointFive
            ? "1.5"
            : v.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return (values, labels);
    }

    protected override Node Build()
    {
        var setting = Global.setting;
        _state = CaptureState();

        var baud = new TextBox { Text = setting.baudRate.ToString(), Watermark = "115200" };
        baud.TextChanged = text =>
        {
            // 清空输入框以便重新键入时不报错；但非数字或越界输入必须给出可见错误并回写实际配置，
            // 对齐旧 UI SettingWindow/Model.Settings 的错误提示与 StatusBar 自定义波特率语义，
            // 避免输入框显示无效值而配置保持原值时用户得不到任何反馈。
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!int.TryParse(text, out var value))
            {
                DeviceState.Shared.Add(ViewHelpers.L("OtherRateFail", "Invalid baud rate"));
                baud.Text = Global.setting.baudRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return;
            }
            // 串口已打开时立即热更新 SerialPort.BaudRate（绝不修改 PortName）；
            // 失败时 TryApplyBaudRate 会校验范围、回滚配置到串口实际波特率并给出提示。
            string message = "";
            var ok = Edit(() => Global.uart.TryApplyBaudRate(value, out message));
            _state = CaptureState();
            if (!ok)
            {
                DeviceState.Shared.Add(message);
                baud.Text = Global.setting.baudRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Invalidate();
            }
        };

        var (parityValues, parityLabels) = GetParityOptions();
        var parity = new ComboBox
        {
            ItemsSource = parityLabels,
            DefaultSelectedIndex = Math.Max(0, Array.IndexOf(parityValues, setting.parity)),
        };
        // 串口已打开时直接热更新 Parity/DataBits/StopBits，失败回滚并提示（绝不修改 PortName）。
        parity.SelectedIndexChanged = index => UpdateSerial(
            Uart.SerialParam.Parity, parityValues[Math.Clamp(index, 0, parityValues.Length - 1)], parity);

        var dataBits = new ComboBox
        {
            ItemsSource = DataBits,
            DefaultSelectedIndex = Math.Max(0, Array.IndexOf(DataBits, setting.dataBits)),
        };
        dataBits.SelectedIndexChanged = index => UpdateSerial(
            Uart.SerialParam.DataBits, DataBits[Math.Clamp(index, 0, DataBits.Length - 1)], dataBits);

        var (stopBitValues, stopBitLabels) = GetStopBitOptions();
        var stopBits = new ComboBox
        {
            ItemsSource = stopBitLabels,
            DefaultSelectedIndex = Math.Max(0, Array.IndexOf(stopBitValues, setting.stopBit)),
        };
        stopBits.SelectedIndexChanged = index => UpdateSerial(
            Uart.SerialParam.StopBits, stopBitValues[Math.Clamp(index, 0, stopBitValues.Length - 1)], stopBits);

        var (encodingCodes, encodingLabels) = GetEncodingOptions();
        var encoding = new ComboBox
        {
            ItemsSource = encodingLabels,
            DefaultSelectedIndex = Math.Max(0, Array.IndexOf(encodingCodes, setting.encoding)),
        };
        encoding.SelectedIndexChanged = index => Update(() =>
        {
            if (index >= 0 && index < encodingCodes.Length) setting.encoding = encodingCodes[index];
        });

        var timeout = new TextBox { Text = setting.timeout.ToString(), Watermark = "50" };
        timeout.TextChanged = text => Update(() =>
        {
            if (int.TryParse(text, out var value)) setting.timeout = value;
        });

        var maxLength = new TextBox { Text = setting.maxLength.ToString(), Watermark = "10240" };
        maxLength.TextChanged = text => Update(() =>
        {
            if (uint.TryParse(text, out var value) && value > 0) setting.maxLength = value;
        });

        var display = new ComboBox
        {
            ItemsSource = new[]
            {
                ViewHelpers.L("ArcDisplayBoth", "Text + Hex"),
                ViewHelpers.L("ArcDisplayText", "Text"),
                ViewHelpers.L("ArcDisplayHex", "Hex"),
            },
            DefaultSelectedIndex = Math.Clamp(setting.showHexFormat, 0, 2),
        };
        display.SelectedIndexChanged = index => Update(() => setting.showHexFormat = Math.Clamp(index, 0, 2));

        var theme = new ComboBox
        {
            ItemsSource = new[]
            {
                ViewHelpers.L("ArcThemeLight", "Light"),
                ViewHelpers.L("ArcThemeDark", "Dark"),
                ViewHelpers.L("ArcThemeSystem", "System"),
            },
            DefaultSelectedIndex = ThemeService.Configured switch
            {
                ThemeService.Dark => 1,
                ThemeService.System => 2,
                _ => 0,
            },
        };
        // 通过 ThemeService 同步 Arc 变量、fluent.css 所需的 data-theme 与原生窗口主题，
        // 并持久化到 settings.json；system 时跟随后端 PrefersDarkChanged 实时切换。
        theme.SelectedIndexChanged = index => Update(() =>
        {
            setting.theme = index switch
            {
                1 => ThemeService.Dark,
                2 => ThemeService.System,
                _ => ThemeService.Light,
            };
            setting.Save();
            ThemeService.Apply(setting.theme);
            DeviceState.Shared.Add(ViewHelpers.L("ArcThemeSaved", "Theme saved and applied"));
        });

        var autoReconnect = Check("ArcAutoReconnect", "Auto reconnect", setting.autoReconnect, value => setting.autoReconnect = value);
        var hexSend = Check("ArcHexSend", "Hex send", setting.hexSend, value => setting.hexSend = value);
        var extraEnter = Check("ArcExtraEnter", "+CRLF", setting.extraEnter, value => setting.extraEnter = value);
        var showSend = Check("ArcShowSend", "Show sent data", setting.showSend, value => setting.showSend = value);
        var showSendRaw = Check("ArcShowSendRaw", "Show raw send", setting.showSendRaw, value => setting.showSendRaw = value);
        var bitDelay = Check("ArcBitDelay", "Split by timeout", setting.bitDelay, value => setting.bitDelay = value);
        var terminal = Check("ArcTerminal", "Terminal mode", setting.terminal, value => setting.terminal = value);
        var enableSymbol = Check("ArcEnableSymbol", "Show symbols", setting.EnableSymbol, value => setting.EnableSymbol = value);
        var disableLog = Check("ArcDisableLog", "Disable log", setting.DisableLog, value => setting.DisableLog = value);
        var topmost = Check("ArcTopmost", "Always on top", setting.topmost, value =>
        {
            setting.topmost = value;
            WindowStateService.ApplyTopmost(this, value);
        });

        var openLog = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcOpenLogFolder", "Open log folder"), OpenLogFolder, ButtonVariant.Secondary);

        var serial = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcBaudRate", "Baud rate"), baud);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcParity", "Parity"), parity);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcDataBits", "Data bits"), dataBits);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcStopBits", "Stop bits"), stopBits);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcEncoding", "Encoding"), encoding);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcTimeout", "Timeout (ms)"), timeout);
        ViewHelpers.AddLabeled(serial, ViewHelpers.L("ArcMaxLength", "Max packet bytes"), maxLength);

        var displayOptions = ViewHelpers.Column(6);
        ViewHelpers.AddLabeled(displayOptions, ViewHelpers.L("ArcView", "View"), display);
        ViewHelpers.AddLabeled(displayOptions, ViewHelpers.L("ArcThemeLabel", "Theme"), theme);
        displayOptions.Children!.Add(showSend);
        displayOptions.Children!.Add(showSendRaw);
        displayOptions.Children!.Add(enableSymbol);
        displayOptions.Children!.Add(disableLog);

        var behavior = ViewHelpers.Column(6);
        behavior.Children!.Add(autoReconnect);
        behavior.Children!.Add(hexSend);
        behavior.Children!.Add(extraEnter);
        behavior.Children!.Add(bitDelay);
        behavior.Children!.Add(terminal);
        behavior.Children!.Add(topmost);
        behavior.Children!.Add(openLog);

        var profile = ViewHelpers.Column(4);
        profile.Children!.Add(ViewHelpers.Text(Global.ProfilePath));

        var scripts = ViewHelpers.Column(10);
        scripts.Children!.Add(new ScriptEditorPanel("user_script_send_convert", setting.sendScript));
        scripts.Children!.Add(new ScriptEditorPanel("user_script_recv_convert", setting.recvScript));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcProfile", "Profile"), ViewHelpers.L("ArcProfile", "Configuration directory"), profile, ArcIcons.Folder));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcSerial", "Serial"), ViewHelpers.L("SettingBasic", "Basic serial port settings"), serial, ArcIcons.Link));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcView", "Display"), ViewHelpers.L("ArcView", "Data display options"), displayOptions, ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcBehavior", "Behavior"), ViewHelpers.L("ArcBehavior", "Send and reconnect options"), behavior, ArcIcons.SlidersHorizontal));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("SettingSendLuaScript", "Lua scripts"), ViewHelpers.L("SettingLuaTestScript", "Send and receive conversion scripts"), scripts, ArcIcons.Code));

        return ViewHelpers.Section(ViewHelpers.L("SettingTitle", "More serial port settings"), ViewHelpers.L("ArcSettingsDesc", "Serial, encoding and protocol preferences"), stack, ArcIcons.Settings);
    }

    /// <summary>
    /// 打开日志目录。RevealAsync 返回 false 或抛异常时给出包含目录路径的可操作提示，
    /// 用户可直接复制该路径在文件管理器中手动打开，而不是静默失败。
    /// </summary>
    private static async void OpenLogFolder()
    {
        var dir = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName);
        try
        {
            Directory.CreateDirectory(dir);
            var revealed = await PlatformServices.Detached.Launcher.RevealAsync(dir).ConfigureAwait(true);
            if (!revealed) ReportRevealFailure(dir, null);
        }
        catch (Exception ex)
        {
            ReportRevealFailure(dir, ex.Message);
        }
    }

    /// <summary>把可复制的目录路径与失败原因写入状态栏/日志，供用户手动打开。</summary>
    internal static void ReportRevealFailure(string dir, string? reason)
    {
        var detail = string.IsNullOrWhiteSpace(reason) ? dir : $"{dir} ({reason})";
        DeviceState.Shared.Add(string.Format(
            ViewHelpers.L("ArcStatusOpenUrlFailed", "Open URL failed: {0}"), detail));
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

    /// <summary>仅记录本页渲染的设置字段，过滤快捷发送等其他页保存配置带来的无关刷新。</summary>
    private static string CaptureState()
    {
        var s = Global.setting;
        return string.Join("|", s.baudRate, s.parity, s.dataBits, s.stopBit, s.encoding,
            s.timeout, s.maxLength, s.showHexFormat, s.theme, s.autoReconnect, s.hexSend, s.extraEnter,
            s.showSend, s.showSendRaw, s.bitDelay, s.terminal, s.EnableSymbol, s.DisableLog, s.topmost);
    }

    private T Edit<T>(Func<T> action)
    {
        _selfEditing = true;
        try { return action(); }
        finally { _selfEditing = false; }
    }

    private void Edit(Action action)
    {
        _selfEditing = true;
        try { action(); }
        finally { _selfEditing = false; }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // 其他入口（DataPage/SendPage）改动同一设置字段时刷新本页控件；自身编辑不重建，保留输入焦点。
        if (_selfEditing) return;
        var current = CaptureState();
        if (current == _state) return;
        _state = current;
        Refresh();
    }

    private void Refresh()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    /// <summary>
    /// 串口参数热更新失败时，TryApplySerialParam 已将 Global.setting 回滚到串口实际值；
    /// 回写控件选中索引并重建设置页，使界面与配置/串口一致（仅失败时重建）。
    /// </summary>
    private void UpdateSerial(Uart.SerialParam param, int value, ComboBox control)
    {
        string message = "";
        var ok = Edit(() => Global.uart.TryApplySerialParam(param, value, out message));
        _state = CaptureState();
        if (ok)
            return;
        DeviceState.Shared.Add(message);
        var actualIndex = param switch
        {
            Uart.SerialParam.Parity => Math.Max(0, Array.IndexOf(Uart.SupportedParityValues, Global.setting.parity)),
            Uart.SerialParam.DataBits => Math.Max(0, Array.IndexOf(DataBits, Global.setting.dataBits)),
            Uart.SerialParam.StopBits => Math.Max(0, Array.IndexOf(Uart.SupportedStopBitValues, Global.setting.stopBit)),
            _ => control.DefaultSelectedIndex,
        };
        control.DefaultSelectedIndex = actualIndex;
        control.SelectedIndex = actualIndex;
        Invalidate();
    }
}
