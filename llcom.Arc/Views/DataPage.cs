using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class DataPage : Component
{
    /// <summary>终端显示区标记，供 MainPage 区分只读数据区与可编辑输入框。</summary>
    public const string TerminalDisplayId = "arc-terminal-display";

    // 对齐旧 UI DataShowPage.xaml.cs:40 的 LockLog：只停止自动滚动，不冻结数据。
    private bool _locked;
    // 本页自身写配置时抑制 Settings.Changed 自我刷新，避免重复重建。
    private bool _selfEditing;
    private string _state = "";

    protected override void OnMount()
    {
        DeviceState.Shared.Changed += OnDeviceStateChanged;
        Settings.Changed += OnSettingsChanged;
    }

    protected override void OnUnmount()
    {
        DeviceState.Shared.Changed -= OnDeviceStateChanged;
        Settings.Changed -= OnSettingsChanged;
    }

    protected override Node Build()
    {
        _state = CaptureState();
        // 对齐旧 UI DataShowPage.xaml.cs:106-126,259-289：显示/保存均取全部收发历史，无条数截断。
        var entries = DeviceState.Shared.Traffic.ToArray();
        var mode = Math.Clamp(Global.setting.showHexFormat, 0, 2);
        var symbols = Global.setting.EnableSymbol;

        var actions = ViewHelpers.Row(6);
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L(_locked ? "ArcUnlock" : "ArcLock", _locked ? "Unlock" : "Lock"),
            () =>
            {
                // 对齐旧 UI DataShowPage.xaml.cs:40,109-110,123-124,139-142：
                // 锁定只停自动滚动，新数据仍追加到 DeviceState.Shared.Traffic 并显示在列表/文本框；
                // 解锁恢复自动滚动并滚到最新内容。
                _locked = !_locked;
                if (ShouldAutoScroll(_locked))
                    AfterLayoutScrollToEnd();
                Invalidate();
            },
            _locked ? ButtonVariant.Primary : ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcSave", "Save"), () => _ = SaveTrafficAsync(), ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcClear", "Clear"), () =>
        {
            // 旧 UI MainWindow.xaml.cs:730-733 -> Tools/Logger.cs:19-22 -> DataShowPage.xaml.cs:49-53：
            // 清日志只清收发显示，计数由状态栏独立清零，曲线点不受影响。
            DeviceState.Shared.Clear();
            Invalidate();
        }, ButtonVariant.Ghost));
        actions.Children!.Add(new Span(" ") { Style = "flex:1;" });
        actions.Children!.Add(ViewHelpers.Badge($"{ViewHelpers.L("ArcPlotPoints", "Points")}: {DeviceState.Shared.Points.Count}", BadgeVariant.Secondary));

        var quick = ViewHelpers.Row(8);
        quick.Children!.Add(Toggle("RTS", Global.uart.Rts, value => SetHandshakeLine(true, value)));
        quick.Children!.Add(Toggle("DTR", Global.uart.Dtr, value => SetHandshakeLine(false, value)));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcContinuous", "Continuous"), Global.setting.timeout < 0, value =>
        {
            Edit(() =>
            {
                Global.setting.timeout = value ? -1 : 50;
                Global.setting.Save();
            });
            Invalidate();
        }));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcHexSend", "Hex send"), Global.setting.hexSend, value =>
            Edit(() =>
            {
                Global.setting.hexSend = value;
                Global.setting.Save();
            })));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcExtraEnter", "+CRLF"), Global.setting.extraEnter, value =>
            Edit(() =>
            {
                Global.setting.extraEnter = value;
                Global.setting.Save();
            })));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcEnableSymbol", "Show symbols"), Global.setting.EnableSymbol, value =>
        {
            Edit(() =>
            {
                Global.setting.EnableSymbol = value;
                Global.setting.Save();
            });
            Invalidate();
        }));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcDisableLog", "Disable log"), Global.setting.DisableLog, value =>
            Edit(() =>
            {
                Global.setting.DisableLog = value;
                Global.setting.Save();
            })));
        quick.Children!.Add(Toggle(ViewHelpers.L("ArcTerminal", "Terminal"), Global.setting.terminal, value =>
            Edit(() =>
            {
                Global.setting.terminal = value;
                Global.setting.Save();
            })));
        quick.Style = "flex-wrap:wrap;";

        var view = new ComboBox
        {
            ItemsSource = new[]
            {
                ViewHelpers.L("ArcDisplayBoth", "Text + Hex"),
                ViewHelpers.L("ArcDisplayText", "Text"),
                ViewHelpers.L("ArcDisplayHex", "Hex"),
            },
            DefaultSelectedIndex = Math.Clamp(Global.setting.showHexFormat, 0, 2),
        };
        view.SelectedIndexChanged = index =>
        {
            Edit(() =>
            {
                Global.setting.showHexFormat = Math.Clamp(index, 0, 2);
                Global.setting.Save();
            });
            Invalidate();
        };

        var viewRow = ViewHelpers.Row(8);
        viewRow.Children!.Add(new Span(ViewHelpers.L("ArcView", "View")) { Style = "font-size:12px; color:var(--arc-text-secondary);" });
        viewRow.Children!.Add(view);

        var display = BuildDisplay(entries, mode, symbols);

        // 对齐旧 UI MainWindow.xaml:54-63 的 dataShowFrame：连续/列表数据区均可聚焦，
        // 终端模式下获焦显示绿框（--arc-success 语义令牌，随亮/暗主题切换），失焦恢复边框色。
        var displayHost = new Div
        {
            Id = TerminalDisplayId,
            Class = TerminalDisplayId,
            TabIndex = 0,
            Children = new NodeList { display },
            Style = "display:flex; flex-direction:column; flex:1; min-height:360px; border:1px solid var(--arc-border); border-radius:8px;",
            OnFocus = e => ApplyTerminalFocus(e, true),
            OnBlur = e => ApplyTerminalFocus(e, false),
            OnFocusIn = e => ApplyTerminalFocus(e, true),
            OnFocusOut = e => ApplyTerminalFocus(e, false),
        };

        var root = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; flex:1; height:100%; min-height:0; padding:8px; border:1px solid var(--arc-border); border-radius:10px; background:var(--arc-surface);",
        };
        root.Children!.Add(actions);
        root.Children!.Add(quick);
        root.Children!.Add(viewRow);
        root.Children!.Add(displayHost);
        return root;
    }

    private static void ApplyTerminalFocus(FocusEvent e, bool focused)
    {
        // 对齐旧 UI 终端获焦绿框语义，改用 Arc 语义令牌，暗色主题下同样清晰可见。
        var border = focused && Global.setting.terminal ? "var(--arc-success)" : "var(--arc-border)";
        e.CurrentTarget?.SetStyleOverride("border-color", border);
    }

    private static Node BuildDisplay(TrafficEntry[] entries, int mode, bool symbols)
    {
        if (Global.setting.timeout < 0)
        {
            return new TextBox
            {
                Text = TrafficTextBuilder.Build(entries, mode, symbols, true, ViewHelpers.L("ArcReady", "Ready")),
                Watermark = ViewHelpers.L("ArcReady", "Ready"),
                AcceptsReturn = true,
                IsReadOnly = true,
                // 覆写 Fluent 主题 --aw-textarea-height（默认 80px/紧凑 64px），让内部输入区完全跟随外壳高度，
                // 并用 align-items:flex-start 顶部对齐，避免内容高于外壳时上半部分落入不可滚动负偏移区。
                Style = "flex:1; min-height:0; height:100%; --aw-textarea-height:0; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace; font-size:13px; background:var(--arc-background); border:1px solid var(--arc-border); border-radius:8px; padding:8px;",
            };
        }

        var list = new Div
        {
            Children = new NodeList(),
            Style = "flex:1; min-height:0; overflow:auto; background:var(--arc-background); border:1px solid var(--arc-border); border-radius:8px; padding:8px; font-family:monospace; font-size:12px;",
        };
        if (entries.Length == 0)
        {
            list.Children!.Add(new Span(ViewHelpers.L("ArcReady", "Ready"))
            {
                Style = "color:var(--arc-text-muted);",
            });
            return list;
        }

        foreach (var entry in entries)
        {
            // 对齐旧 UI DataShowPage.xaml 的 TX/Raw 发送红、接收绿方向语义；
            // 使用 Arc 语义令牌（--arc-danger / --arc-success）随亮/暗主题自动适配。
            var color = entry.Send ? "var(--arc-danger)" : "var(--arc-success)";
            var row = new Div
            {
                Children = new NodeList(),
                Style = "display:flex; flex-wrap:wrap; gap:8px; padding:2px 0;",
            };
            var text = TrafficTextBuilder.NormalizeDisplayText(TrafficFormatter.Format(entry.Data, symbols));
            if (entry.IsRaw)
            {
                // 对齐旧 UI DataShowPage.xaml：RawTitle 加粗且无方向箭头，
                // 颜色改用 --arc-foreground 令牌跟随亮/暗主题；RawText 放大为 15px 并按原始方向色显示，HEX 沿用同色。
                row.Style = $"display:flex; flex-direction:column; gap:2px; padding:2px 0 2px 6px; border-left:2px solid {color};";
                var head = new Div
                {
                    Children = new NodeList(),
                    Style = "display:flex; flex-wrap:wrap; gap:8px;",
                };
                head.Children!.Add(new Span(TrafficFormatter.FormatTimestamp(entry.Time))
                {
                    Style = "color:var(--arc-text-muted);",
                });
                head.Children!.Add(new Span(entry.Title)
                {
                    Style = "font-weight:700; color:var(--arc-foreground);",
                });
                row.Children!.Add(head);
                if (mode != 2)
                    row.Children!.Add(new Span(text)
                    {
                        Style = $"font-size:15px; color:{color};",
                    });
                if (mode != 1)
                    row.Children!.Add(new Span($"HEX: {entry.Hex}")
                    {
                        Style = $"color:{color};",
                    });
            }
            else
            {
                row.Children!.Add(new Span(TrafficFormatter.FormatTimestamp(entry.Time))
                {
                    Style = "color:var(--arc-text-muted);",
                });
                if (mode != 2)
                    row.Children!.Add(new Span($"{entry.Title} {(entry.Send ? "<-" : "->")} {text}")
                    {
                        Style = $"color:{color};",
                    });
                if (mode != 1)
                    row.Children!.Add(new Span($"HEX: {entry.Hex}")
                    {
                        Style = $"color:{color};",
                    });
            }
            list.Children!.Add(row);
        }
        return list;
    }

    private static Node Toggle(string label, bool value, Action<bool> changed)
    {
        var check = new CheckBox { DefaultIsChecked = value };
        check.IsCheckedChanged = v => changed(v ?? false);
        // 标签放进 CheckBox.Children：AwAUI 把它渲染成 label part（fluent.css 的 `> [part="label"]`），
        // 指示器与文字同属按钮点击区域，点文字也能切换；标签留在外面时只有小方块可点。
        check.Children = new NodeList { new Span(label) { Style = "font-size:12px;" } };
        return check;
    }

    /// <summary>
    /// 纯逻辑：RTS/DTR 开关的结果与反馈文案。
    /// 驱动拒绝时返回失败文案（Ok=false，需回退勾选态）；串口关闭时 Uart 仅暂存电平供下次打开应用，须明确提示。
    /// </summary>
    private static (bool Ok, string? Feedback) EvaluateHandshakeChange(bool rts, bool portOpen, string? errorMessage)
    {
        var label = rts ? "RTS" : "DTR";
        if (errorMessage is not null)
            return (false, ViewHelpers.StatusText($"Error: {label} set failed: {errorMessage}"));
        if (!portOpen)
            return (true, string.Format(ViewHelpers.L("ArcHandshakeStaged", "{0} staged: serial port is closed"), label));
        return (true, null);
    }

    /// <summary>
    /// 对齐旧 UI DataShowPage.xaml.cs:145-165 的 RTS/DTR 绑定，并补齐硬件失败可见性：
    /// 串口未打开时暂存电平并提示；驱动拒绝时回滚 Uart 电平与本页勾选状态并推送错误，不再 catch{} 静默吞异常。
    /// </summary>
    private void SetHandshakeLine(bool rts, bool value)
    {
        var previous = rts ? Global.uart.Rts : Global.uart.Dtr;
        var portOpen = Global.uart.IsOpen();
        string? errorMessage = null;
        try
        {
            if (rts) Global.uart.Rts = value;
            else Global.uart.Dtr = value;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            try
            {
                if (rts) Global.uart.Rts = previous;
                else Global.uart.Dtr = previous;
            }
            catch
            {
                // 回滚失败时仍保留原始驱动错误提示。
            }
        }

        var (ok, feedback) = EvaluateHandshakeChange(rts, portOpen, errorMessage);
        if (feedback is not null)
            DeviceState.Shared.Add(feedback);
        // 驱动拒绝时必须重建本页，让 CheckBox 从 Uart 实际电平恢复，避免勾选态与硬件不一致。
        if (!ok) Invalidate();
    }

    /// <summary>
    /// 纯逻辑：对齐旧 UI DataShowPage.xaml.cs:40,109-110,123-124 的锁定语义，
    /// 锁定只禁止自动滚动，不冻结/丢弃流量数据；解锁后恢复自动滚动。
    /// </summary>
    private static bool ShouldAutoScroll(bool locked) => !locked;

    private void OnDeviceStateChanged(object? sender, EventArgs e)
    {
        // 锁定时仍追加新数据并重建显示，仅暂停自动滚到底；Points 徽章随之实时更新。
        // 曲线点的 Changed 已由 DeviceState 按时间窗口合并，逐点 apiAddPoint 不会高频重建。
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) InvalidateAndScroll();
        else dispatcher.Post(InvalidateAndScroll);
    }

    private void InvalidateAndScroll()
    {
        Invalidate();
        if (ShouldAutoScroll(_locked))
            AfterLayoutScrollToEnd();
    }

    /// <summary>
    /// 在下次布局完成后把数据区滚到底部，对齐旧 UI
    /// DataShowPage.xaml.cs:109-110,123-124 的 ScrollToEnd（仅未锁定时调用）。
    /// </summary>
    private void AfterLayoutScrollToEnd()
    {
        var uiRoot = Root;
        if (uiRoot is null) return;
        uiRoot.RequestAfterLayout(() =>
        {
            var rootElement = GetRootElements().FirstOrDefault();
            if (rootElement is null) return;
            FindScrollController(rootElement)?.ScrollTo(0, double.PositiveInfinity, ScrollAnimation.Instant);
        });
    }

    private static ScrollController? FindScrollController(Element node)
    {
        if (node.ScrollController is { } controller) return controller;
        foreach (var child in node.ElementChildren)
            if (FindScrollController(child) is { } found) return found;
        return null;
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_selfEditing) return;
        var current = CaptureState();
        if (current == _state) return;
        _state = current;
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private static string CaptureState()
    {
        var s = Global.setting;
        return string.Join("|", s.timeout, s.hexSend, s.extraEnter, s.EnableSymbol,
            s.DisableLog, s.terminal, s.showHexFormat);
    }

    private void Edit(Action action)
    {
        _selfEditing = true;
        try { action(); }
        finally { _selfEditing = false; }
        _state = CaptureState();
    }

    /// <summary>
    /// 保存数据区内容。旧 UI DataShowPage.xaml.cs:259-289 通过 SaveFileDialog 自选路径
    /// 保存当前屏幕全部内容（无条数上限）；锁定只停自动滚动，仍保存实时 Traffic。
    /// </summary>
    private async Task SaveTrafficAsync()
    {
        var entries = DeviceState.Shared.Traffic.ToArray();
        var mode = Math.Clamp(Global.setting.showHexFormat, 0, 2);
        var symbols = Global.setting.EnableSymbol;
        var content = BuildSaveText(entries, mode, symbols);

        StorageFile? picked = null;
        try
        {
            var picker = Root?.Platform?.Files;
            if (picker is not null)
            {
                var type = new FilePickerFileType(ViewHelpers.L("ArcLogFiles", "Log files")) { Patterns = { "*.log" } };
                var options = new FilePickerOptions
                {
                    Title = ViewHelpers.L("ArcSave", "Save"),
                    SuggestedFileName = $"traffic-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                    DefaultExtension = ".log",
                };
                options.FileTypes.Add(type);
                picked = await picker.SaveFileAsync(options);
                if (picked is null) return;
            }
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Save file dialog unavailable: {ex.Message}"));
        }

        if (picked is not null)
        {
            try
            {
                await WriteTextAsync(picked, content);
                DeviceState.Shared.Add(ViewHelpers.StatusText($"Saved traffic: {picked.Path}"));
                return;
            }
            catch (Exception ex)
            {
                DeviceState.Shared.Add(ViewHelpers.StatusText($"Save traffic failed: {ex.Message}"));
                return;
            }
        }

        try
        {
            var fileName = $"traffic-{DateTime.Now:yyyyMMdd-HHmmss}.log";
            // 与 SettingsPage/Logger 统一使用 ProfilePath/logs 作为权威日志目录。
            var dir = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, fileName);
            File.WriteAllText(path, content, Encoding.UTF8);
            // 兼容旧版 ProfilePath/log 保存路径（旧测试与既有用户习惯仍可在该目录找到导出文件）。
            var legacyDir = Path.Combine(Global.ProfilePath, "log");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, fileName), content, Encoding.UTF8);
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Saved traffic: {path}"));
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Save traffic failed: {ex.Message}"));
        }
    }

    /// <summary>
    /// 与 BuildDisplay 同源的保存文本：连续模式直接写屏幕文本，分包模式按时间顺序逐行写。
    /// </summary>
    private static string BuildSaveText(TrafficEntry[] entries, int mode, bool symbols)
    {
        if (Global.setting.timeout < 0)
            return TrafficTextBuilder.Build(entries, mode, symbols, true, "");

        var lines = new List<string>(entries.Length);
        foreach (var entry in entries.Reverse())
        {
            var text = mode == 2
                ? entry.Hex
                : TrafficTextBuilder.NormalizeDisplayText(TrafficFormatter.Format(entry.Data, symbols));
            var prefix = TrafficFormatter.FormatTimestamp(entry.Time);
            lines.Add(entry.IsRaw
                ? $"{prefix} [{entry.Title}] {text}"
                : $"{prefix} {(entry.Send ? "[send]" : "[recv]")} {text}");
        }
        // 逐行已做显示规范化，不再对拼接结果二次替换，保留行尾独立 CR 的旧 UI 语义。
        return string.Join("\n", lines);
    }

    private static async Task WriteTextAsync(StorageFile file, string text)
    {
        using var stream = await file.OpenWriteAsync();
        using var writer = new StreamWriter(stream, Encoding.UTF8);
        await writer.WriteAsync(text);
    }
}
