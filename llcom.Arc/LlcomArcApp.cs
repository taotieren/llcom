using AwA.Arc;
using AwAUI;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Views;

namespace Llcom.Arc;

public sealed class LlcomArcApp : Application
{
    public override void Initialize()
    {
        ArcControls.Register();
        ArcTheme.Register();
        AppTheme.Use("arc");
        // 首次渲染前同步 Arc 与 Fluent 明暗：ArcTheme.Apply 只写 --arc-*，
        // fluent.css 基础控件样式另需根上的 data-theme，由 ThemeService 统一设置。
        ThemeService.Apply(Tools.Global.setting.theme);
    }

    protected override Node CreateMainView() => new MainPage();

    protected override void ConfigureMainWindow(WindowOptions options)
    {
        var setting = Tools.Global.setting;
        options.Title = ViewHelpers.L("AppTitle", "LLCOM - Debug serial port with Lua!");
        options.MinWidth = WindowStateService.MinWidth;
        options.MinHeight = WindowStateService.MinHeight;
        options.Theme = ThemeService.ToWindowTheme(setting.theme);

        // 按当前屏幕 WorkingArea（逻辑坐标）校验保存位置/尺寸，
        // 外接屏断开或 DPI 变化后回退居中并夹取尺寸，避免窗口完全离屏无法拖回。
        var placement = WindowStateService.ResolveRestorePlacement(setting, Platform?.Backend?.Screens);
        options.Size = placement.Size;
        if (placement.Position is { } position)
        {
            options.Position = position;
            options.StartupLocation = placement.StartupLocation;
        }
        else
        {
            options.Position = null;
            options.StartupLocation = placement.StartupLocation;
        }

        options.Topmost = setting.topmost;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        // 先触发 Tools.Global.setting 的静态初始化（Settings.Load），再读取 LastLoadError，
        // 保证配置损坏时启动阶段能拿到备份恢复提示。
        _ = Tools.Global.setting;
        PublishLoadErrorIfAny();
        ThemeService.WindowThemeChanged += OnWindowThemeChanged;
        ThemeService.BindAppearance(Platform?.Backend?.GetService<IAppearancePreference>());
        McpHttpServer.Shared.StartIfEnabled();
        Models.Settings.Changed -= OnMcpSettingsChanged;
        Models.Settings.Changed += OnMcpSettingsChanged;
        HookMainWindowStateSaving();
        LuaApis.InputBoxHandler = ShowInputBoxAsync;
        LanguageService.Instance.Changed += OnTitleLanguageChanged;
    }

    /// <summary>系统明暗或设置主题变化时同步原生窗口主题，使标题栏与内容区一致。</summary>
    private void OnWindowThemeChanged(WindowTheme theme)
    {
        if (WindowManager?.MainWindow is { } mainWindow)
            mainWindow.Theme = theme;
    }

    /// <summary>设置保存后按当前开关/监听地址决定是否启停内置 MCP HTTP 服务端。</summary>
    private static void OnMcpSettingsChanged(object? sender, EventArgs e)
        => McpHttpServer.Shared.StartIfEnabled();

    /// <summary>切换语言时同步主窗口标题，与旧 UI MainWindow.xaml:12 的 DynamicResource AppTitle 一致。</summary>
    private void OnTitleLanguageChanged(object? sender, EventArgs e)
    {
        if (WindowManager?.MainWindow is { } mainWindow)
            mainWindow.Title = ViewHelpers.L("AppTitle", "LLCOM - Debug serial port with Lua!");
    }

    /// <summary>
    /// 把 Settings.LastLoadError 转成非阻塞状态提示（含原配置路径与 .bakup 恢复路径）。
    /// </summary>
    public static string? BuildLoadErrorNotice(string? loadError)
        => string.IsNullOrWhiteSpace(loadError) ? null : $"Settings load failed: {loadError.Trim()}";

    /// <summary>
    /// 对齐旧 llcom/Tools/Global.cs:164-180 的备份恢复提示，但不弹模态框、不退出进程：
    /// 通过 DeviceState.Shared.Add 推送到状态栏/日志，StatusBar 订阅 Changed 后刷新。
    /// </summary>
    public static void PublishLoadErrorIfAny()
    {
        var notice = BuildLoadErrorNotice(Models.Settings.LastLoadError);
        if (notice is null) return;
        DeviceState.Shared.Add(notice);
    }

    public override void OnExit(int exitCode)
    {
        Models.Settings.Changed -= OnMcpSettingsChanged;
        ThemeService.WindowThemeChanged -= OnWindowThemeChanged;
        ThemeService.BindAppearance(null);
        McpHttpServer.Shared.Stop();
        LanguageService.Instance.Changed -= OnTitleLanguageChanged;
        LuaApis.InputBoxHandler = null;
        // 兜底：窗口关闭事件未触发的退出路径也尽量保存一次。
        WindowStateService.SavePlacement(WindowManager?.MainWindow, Tools.Global.setting);
        // 退出时释放 PTY master fd 与桥接独占的真实串口。
        PtyBridgeService.Shared.Stop();
        base.OnExit(exitCode);
    }

    private sealed record InputBoxResult(bool Ok, string Value);

    /// <summary>
    /// Lua apiInputBox 的真实模态输入实现。Lua 回调通常运行在后台线程，
    /// 因此先切到 UI 线程再显示模态窗口，用 ShowDialogAsync 等待用户输入。
    /// </summary>
    private async Task<(bool Ok, string Value)> ShowInputBoxAsync(string prompt, string defaultInput, string? title)
    {
        var fallback = defaultInput ?? "";
        var dispatcher = Platform?.Backend?.Dispatcher
            ?? WindowManager?.MainWindow?.Platform?.Backend?.Dispatcher;
        if (dispatcher is null) return (false, fallback);

        if (dispatcher.CheckAccess())
            return await ShowInputBoxOnUiThreadAsync(prompt, defaultInput, title).ConfigureAwait(false);

        var tcs = new TaskCompletionSource<(bool Ok, string Value)>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            _ = ShowInputBoxOnUiThreadAsync(prompt, defaultInput, title)
                .ContinueWith(t => tcs.TrySetResult(t.IsFaulted ? (false, fallback) : t.Result), TaskScheduler.Default);
        });
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task<(bool Ok, string Value)> ShowInputBoxOnUiThreadAsync(string prompt, string? defaultInput, string? title)
    {
        var fallback = defaultInput ?? "";
        var owner = WindowManager?.MainWindow;
        if (owner is null) return (false, fallback);

        var current = defaultInput ?? "";
        var dialog = new Window(new WindowOptions
        {
            Title = string.IsNullOrWhiteSpace(title)
                ? ViewHelpers.L("InputDialogTitle", "Input")
                : title,
            Size = new Size(440, 190),
            Resizable = false,
            ShowInTaskbar = false,
            StartupLocation = WindowStartupLocation.CenterOwner,
            Theme = ThemeService.ToWindowTheme(Tools.Global.setting.theme),
        });

        void Confirm() => dialog.Close(new InputBoxResult(true, current));
        void Cancel() => dialog.Close(new InputBoxResult(false, fallback));

        var input = new TextBox
        {
            Text = current,
            Watermark = prompt,
            Style = "width:100%;",
        };
        input.TextChanged = text => current = text;
        input.OnSubmit = _ => Confirm();

        var actions = ViewHelpers.Row(8);
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("InputDialogConfirm", "OK"), Confirm, ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("InputDialogCancel", "Cancel"), Cancel, ButtonVariant.Ghost));

        var body = ViewHelpers.Column(12);
        body.Children!.Add(new Span(prompt) { Style = "font-size:13px;" });
        body.Children!.Add(input);
        body.Children!.Add(actions);

        var container = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; gap:12px; padding:18px; background:var(--arc-background); color:var(--arc-foreground);",
        };
        container.Children!.Add(body);
        dialog.Content = container;

        // ShowDialogAsync 之后才会创建 Host/Root，因此在 Opened（宿主与内容均已挂载）中
        // 附加主题，并在布局完成后聚焦/全选输入框，对齐旧 WPF InputDialogWindow.xaml.cs:42-48。
        dialog.Opened += _ =>
        {
            try
            {
                if (dialog.Host?.Root is not { } root) return;
                ThemeService.ApplyToRoot(root);
                root.RequestAfterLayout(() =>
                {
                    try { FocusInputBox(root); }
                    catch { /* 对话框在布局回调前关闭时忽略 */ }
                });
            }
            catch
            {
                // 主题附加或聚焦失败时仍使用内联样式兜底显示。
            }
        };

        try
        {
            var result = await dialog.ShowDialogAsync<InputBoxResult?>(owner, CancellationToken.None).ConfigureAwait(false);
            return result is { Ok: true } ? (true, result.Value) : (false, fallback);
        }
        catch
        {
            return (false, fallback);
        }
    }

    /// <summary>聚焦模态输入框的 [part="input"] 元素并全选其默认文本。</summary>
    internal static void FocusInputBox(UIRoot? root)
    {
        if (root is null) return;
        if (FindInputPart(root.RootElement) is { } part)
            part.Focus();
        // AwAUI 的 InputElement.SelectAll 选中 TextBox 自身文本，
        // 等价于旧 WPF InputText.SelectAll()，不会选中提示/按钮文字。
        root.Input.TextInputTarget?.SelectAll();
    }

    private static Element? FindInputPart(Element node)
    {
        if (string.Equals(node.GetAttribute("part"), "input", StringComparison.Ordinal))
            return node;
        foreach (var child in node.ElementChildren)
            if (FindInputPart(child) is { } found) return found;
        return null;
    }

    /// <summary>
    /// 仅跟踪主窗口，避免子窗口/对话框关闭时覆盖主窗口的位置与尺寸。
    /// ClosingRequested 在窗口真正销毁前触发，Closed 作为兜底，
    /// 两者都写同一份配置，重复写入是幂等的。
    /// </summary>
    private void HookMainWindowStateSaving()
    {
        var setting = Tools.Global.setting;
        var manager = WindowManager;
        if (manager is null) return;

        void Attach(Window? window)
        {
            if (window is null) return;
            var isMain = ReferenceEquals(window, manager.MainWindow) || window.Content is MainPage;
            if (!isMain) return;

            window.ClosingRequested += _ => WindowStateService.SavePlacement(window, setting);
            window.Closed += _ => WindowStateService.SavePlacement(window, setting);
        }

        Attach(manager.MainWindow);
        manager.WindowOpened += Attach;
    }
}
