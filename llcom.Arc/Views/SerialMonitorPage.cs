using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 旧 UI“串口监听”入口的跨平台诚实替代页。
///
/// 旧实现（llcom/Pages/SerialMonitorPage.xaml.cs）依赖 Windows/x86 的 serial_monitor.dll，
/// 通过 MonitorComm/UnMonitorComm 捕获指定进程中 COM 口的收发数据。
/// 本页不引用也不声明这些 P/Invoke，因此不会提供旧版“开始/停止监听”按钮，
/// 更不会声称当前构建能够捕获进程串口数据；只展示真实的能力状态与可行的替代方案。
/// Linux/macOS 下额外提供基于 Unix PTY 的真实桥接分区，把真实串口暴露为 PTY slave 路径。
/// </summary>
public sealed class SerialMonitorPage : Component
{
    private readonly SerialMonitorStatus _status = SerialMonitorService.Detect();

    private IReadOnlyList<string> _processes = Array.Empty<string>();
    private IReadOnlyList<string> _ports = Array.Empty<string>();
    private string[] _bridgePorts = Array.Empty<string>();
    private string _bridgeSelectedPort = "";
    private string _bridgeStartError = "";

    public SerialMonitorPage()
    {
        if (_status.CanEnumerate) RefreshLists();
    }

    protected override void OnMount()
    {
        PtyBridgeService.Shared.StatusChanged -= OnBridgeStatusChanged;
        PtyBridgeService.Shared.StatusChanged += OnBridgeStatusChanged;
    }

    protected override void OnUnmount()
    {
        PtyBridgeService.Shared.StatusChanged -= OnBridgeStatusChanged;
    }

    protected override Node Build()
    {
        var stack = ViewHelpers.Column(12);

        var status = ViewHelpers.Column(8);
        status.Children!.Add(ViewHelpers.Badge(
            _status.Summary,
            _status.CanEnumerate ? BadgeVariant.Warning : BadgeVariant.Secondary));
        status.Children!.Add(ViewHelpers.Text(_status.Reason));
        status.Children!.Add(ViewHelpers.Text(
            $"{ViewHelpers.L("ArcPlatform", "Platform")}: {_status.PlatformName} / {_status.Architecture}"));
        status.Children!.Add(ViewHelpers.Text(
            $"{SerialMonitorService.NativeLibraryName}: " +
            (_status.NativeDllPresent
                ? ViewHelpers.L("ArcPresent", "present")
                : ViewHelpers.L("ArcMissing", "missing"))));
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcStatus", "Status"),
            ViewHelpers.L("ArcSerialMonitorStatusDesc", "Legacy native monitor capability on this platform"),
            status,
            ArcIcons.Activity));

        var alternatives = ViewHelpers.Column(8);
        alternatives.Children!.Add(ViewHelpers.Text(_status.Suggestion));
        stack.Children!.Add(ViewHelpers.Section(
            ViewHelpers.L("ArcAlternatives", "Alternatives"),
            ViewHelpers.L("ArcSerialMonitorAlternativesDesc", "Supported ways to watch serial traffic"),
            alternatives,
            ArcIcons.Link));

        // 只有 Windows/x86 且找到 DLL 时才展示进程/COM 列表；否则连列表都不显示，避免暗示可监听。
        if (_status.CanEnumerate)
        {
            var targets = ViewHelpers.Column(8);
            targets.Children!.Add(ViewHelpers.Text(ViewHelpers.L(
                "ArcSerialMonitorNotEnabledNotice",
                "当前构建未启用 / Native calls are not enabled in this build; the lists below are read-only.")));
            // 跨平台构建没有真实启停逻辑：不提供无行为的刷新按钮，仅保留只读列表说明与禁用下拉。
            var processCombo = new ComboBox
            {
                ItemsSource = _processes,
                DefaultSelectedIndex = _processes.Count > 0 ? 0 : -1,
                IsEnabled = false,
                Disabled = true,
            };
            var portCombo = new ComboBox
            {
                ItemsSource = _ports,
                DefaultSelectedIndex = _ports.Count > 0 ? 0 : -1,
                IsEnabled = false,
                Disabled = true,
            };
            ViewHelpers.AddLabeled(targets, ViewHelpers.L("ArcProcess", "Process"), processCombo);
            ViewHelpers.AddLabeled(targets, ViewHelpers.L("ArcSerialPort", "Serial port"), portCombo);

            stack.Children!.Add(ViewHelpers.Section(
                ViewHelpers.L("ArcTargets", "Targets"),
                ViewHelpers.L("ArcSerialMonitorTargetsDesc", "Read-only process and COM port preview"),
                targets,
                ArcIcons.List));
        }

        stack.Children!.Add(BuildPtyBridgeSection());

        return ViewHelpers.Section(
            ViewHelpers.L("SerialMonitorHeader", "Serial Monitor"),
            ViewHelpers.L("ArcSerialMonitorDesc", "Legacy Windows/x86 native serial monitor - capability check"),
            stack,
            ArcIcons.Activity);
    }

    private Node BuildPtyBridgeSection()
    {
        var description = ViewHelpers.L(
            "ArcPtyBridgeDesc",
            "Bridge a real serial port to a Unix PTY slave (e.g. /dev/pts/N) and forward traffic both ways. " +
            "The real port is exclusive: close the Serial page connection first.");

        if (!PtyBridgeService.IsPlatformSupported)
        {
            var unsupported = ViewHelpers.Column(8);
            unsupported.Children!.Add(ViewHelpers.Text(ViewHelpers.L(
                "ArcPtyBridgeUnsupported",
                "PTY bridge requires Linux or macOS; Windows keeps the legacy serial monitor capability check above.")));
            return ViewHelpers.Section(
                ViewHelpers.L("ArcPtyBridgeSection", "PTY bridge"),
                description,
                unsupported,
                ArcIcons.Link);
        }

        var setting = Global.setting;
        var status = PtyBridgeService.Shared.Status;
        var nativePty = PtyBridgeService.IsNativePtyAvailable;
        _bridgePorts = new SerialPortCatalog().ListPorts().ToArray();
        if (!string.IsNullOrEmpty(_bridgeSelectedPort) &&
            Array.IndexOf(_bridgePorts, _bridgeSelectedPort) < 0)
            _bridgeSelectedPort = "";
        if (string.IsNullOrEmpty(_bridgeSelectedPort) && _bridgePorts.Length > 0)
            _bridgeSelectedPort = _bridgePorts[0];

        var body = ViewHelpers.Column(10);
        body.Children!.Add(ViewHelpers.Text(string.Format(
            ViewHelpers.L("ArcPtyBridgeParams", "Serial parameters (from main settings): {0} baud, {1}, {2} data bits, {3} stop bits"),
            setting.baudRate, ParityLabel(setting.parity), setting.dataBits, StopBitLabel(setting.stopBit))));

        var port = new ComboBox
        {
            ItemsSource = _bridgePorts,
            DefaultSelectedIndex = _bridgeSelectedPort.Length > 0
                ? Math.Max(0, Array.IndexOf(_bridgePorts, _bridgeSelectedPort))
                : -1,
            IsEnabled = _bridgePorts.Length > 0,
            Disabled = _bridgePorts.Length == 0,
        };
        port.SelectedIndexChanged = index =>
        {
            if (index >= 0 && index < _bridgePorts.Length)
                _bridgeSelectedPort = _bridgePorts[index];
        };
        ViewHelpers.AddLabeled(body, ViewHelpers.L("ArcPtyBridgeRealPort", "Real serial port"), port);
        if (_bridgePorts.Length == 0)
            body.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcNoSerialPort", "No serial port")));

        if (!nativePty)
        {
            body.Children!.Add(ViewHelpers.Badge(
                ViewHelpers.L(
                    "ArcPtyBridgeNoPtyDevice",
                    "No native PTY device (/dev/ptmx or /dev/pts) is available; PTY bridge cannot start."),
                BadgeVariant.Warning));
        }

        var actions = ViewHelpers.Row(8);
        var start = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcPtyBridgeStart", "Start PTY bridge"),
            () =>
            {
                _bridgeStartError = "";
                if (!PtyBridgeService.IsNativePtyAvailable || string.IsNullOrEmpty(_bridgeSelectedPort))
                {
                    _bridgeStartError = ViewHelpers.L("ArcNoSerialPort", "No serial port");
                    Refresh();
                    return;
                }
                var current = Global.setting;
                // 不自行打开 Global.uart，避免与主串口页争抢同一真实串口；
                // PtyBridgeService.Start 会检查主串口是否已占用同一端口，启动失败时直接展示 Status.Error。
                if (!PtyBridgeService.Shared.Start(
                        _bridgeSelectedPort, current.baudRate, current.parity, current.dataBits, current.stopBit))
                {
                    _bridgeStartError = PtyBridgeService.Shared.Status.Error ?? "";
                    Refresh();
                }
            },
            ButtonVariant.Primary);
        start.Disabled = !nativePty || _bridgePorts.Length == 0;
        actions.Children!.Add(start);
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcPtyBridgeStop", "Stop PTY bridge"),
            () =>
            {
                _bridgeStartError = "";
                PtyBridgeService.Shared.Stop();
                Refresh();
            },
            ButtonVariant.Secondary));
        actions.Style = "flex-wrap:wrap;";
        body.Children!.Add(actions);

        var stateText = status.State switch
        {
            PtyBridgeState.Running =>
                $"{ViewHelpers.L("ArcPtyBridgeRunning", "PTY bridge running: ")}{status.SlavePath ?? ""}",
            PtyBridgeState.Error =>
                $"{ViewHelpers.L("ArcPtyBridgeError", "PTY bridge error: ")}{status.Error ?? _bridgeStartError}",
            _ => ViewHelpers.L("ArcPtyBridgeIdle", "PTY bridge idle"),
        };
        body.Children!.Add(ViewHelpers.Badge(
            stateText,
            status.State == PtyBridgeState.Error ? BadgeVariant.Warning : BadgeVariant.Secondary));

        var pathRow = ViewHelpers.Row(8);
        pathRow.Children!.Add(ViewHelpers.Text(
            $"{ViewHelpers.L("ArcPtyBridgeSlavePath", "PTY slave path: ")}{status.SlavePath ?? ""}"));
        // 没有可用 slave 路径时不留可点却无行为的按钮。
        var copy = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcPtyBridgeCopyPath", "Copy path"),
            () => CopySlavePath(status.SlavePath),
            ButtonVariant.Ghost);
        copy.Disabled = string.IsNullOrWhiteSpace(status.SlavePath);
        pathRow.Children!.Add(copy);
        pathRow.Style = "flex-wrap:wrap;";
        body.Children!.Add(pathRow);

        body.Children!.Add(ViewHelpers.Text(string.Format(
            ViewHelpers.L("ArcPtyBridgeCounters", "Target → device: {0} bytes | Device → target: {1} bytes"),
            status.TargetToDeviceBytes, status.DeviceToTargetBytes)));

        return ViewHelpers.Section(
            ViewHelpers.L("ArcPtyBridgeSection", "PTY bridge"),
            description,
            body,
            ArcIcons.Link);
    }

    private void CopySlavePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (!Platform.Clipboard.IsSupported)
            {
                DeviceState.Shared.Add(path);
                return;
            }
            _ = Platform.Clipboard.SetTextAsync(path).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result)
                    DeviceState.Shared.Add(ViewHelpers.StatusText("Copied"));
                else
                    DeviceState.Shared.Add(path);
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Copy failed: {ex.Message}"));
        }
    }

    private void OnBridgeStatusChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private static string ParityLabel(int parity) => parity switch
    {
        1 => ViewHelpers.L("SettingParityOdd", "Odd"),
        2 => ViewHelpers.L("SettingParityEven", "Even"),
        3 => ViewHelpers.L("SettingParityMark", "Mark"),
        4 => ViewHelpers.L("SettingParitySpace", "Space"),
        _ => ViewHelpers.L("SettingParityNone", "None"),
    };

    private static string StopBitLabel(int stopBit) => stopBit switch
    {
        2 => "2",
        3 => "1.5",
        _ => "1",
    };

    private void RefreshLists()
    {
        _processes = SerialMonitorService.ListProcesses();
        _ports = SerialMonitorService.ListSerialPorts();
    }
}
