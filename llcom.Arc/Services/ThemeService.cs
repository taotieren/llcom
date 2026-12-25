using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 统一亮色/暗色/跟随系统主题切换与持久化同步。
/// AwA.Arc 的 ArcTheme.Apply 仅在 UIRoot 上写入 --arc-* CSS 变量与 data-aw-theme/data-arc-theme；
/// Program.cs 注入的 fluent.css 基础控件样式（aw-checkbox/aw-textbox 等）通过
/// :root[data-aw-fluent][data-theme="dark"|"light"] 选择调色板，未指定 data-theme 时跟随系统
/// prefers-color-scheme，导致 Arc 与 Fluent 明暗错配。因此每个 UIRoot 除 Attach ArcTheme 外，
/// 还必须同步写 data-theme，并在后续切换时一并更新所有已登记的根（含模态对话框）。
/// 选择 system 时订阅后端 IAppearancePreference.PrefersDarkChanged，运行时系统明暗变化同步
/// ArcTheme + data-theme + 原生窗口 WindowTheme，避免标题栏与内容区明暗不一致。
/// </summary>
public static class ThemeService
{
    public const string Light = "light";
    public const string Dark = "dark";
    public const string System = "system";

    private static readonly object RootsLock = new();
    private static readonly List<WeakReference<UIRoot>> Roots = new();
    private static IAppearancePreference? _appearance;
    private static bool _prefersDark;

    /// <summary>原生窗口主题变化时通知宿主同步 Window.Theme（system 时交给后端跟随系统）。</summary>
    public static event Action<WindowTheme>? WindowThemeChanged;

    /// <summary>仅 dark/system（大小写不敏感）视为有效，其余包括 null/空/非法值一律回退亮色（对齐旧 WPF AdonisUI Light）。</summary>
    public static string Normalize(string? value)
    {
        if (string.Equals(value, Dark, StringComparison.OrdinalIgnoreCase)) return Dark;
        if (string.Equals(value, System, StringComparison.OrdinalIgnoreCase)) return System;
        return Light;
    }

    /// <summary>持久化配置中的主题模式（light/dark/system）。</summary>
    public static string Configured => Normalize(Global.setting.theme);

    /// <summary>当前系统是否偏好暗色；无后端信息时按亮色处理。</summary>
    public static bool PrefersDark => _appearance?.PrefersDark ?? _prefersDark;

    /// <summary>解析为实际生效的 light/dark（system 由 PrefersDark 决定）。</summary>
    public static string Resolve(string? theme) => Normalize(theme) switch
    {
        Dark => Dark,
        System => PrefersDark ? Dark : Light,
        _ => Light,
    };

    /// <summary>当前生效主题，权威来源为持久化配置 Global.setting.theme 与系统偏好。</summary>
    public static string Current => Resolve(Global.setting.theme);

    /// <summary>映射为 AwAUI 原生标题栏主题；system 时由后端跟随系统。</summary>
    public static WindowTheme ToWindowTheme(string? theme) => Normalize(theme) switch
    {
        Dark => WindowTheme.Dark,
        System => WindowTheme.System,
        _ => WindowTheme.Light,
    };

    /// <summary>
    /// 绑定平台外观偏好监听：PrefersDarkChanged 时若配置为 system，则同步 ArcTheme、
    /// 所有已登记 UIRoot 的 data-theme 与原生窗口主题。重复调用幂等。
    /// </summary>
    public static void BindAppearance(IAppearancePreference? preference)
    {
        if (ReferenceEquals(_appearance, preference)) return;
        if (_appearance is not null) _appearance.PrefersDarkChanged -= OnPrefersDarkChanged;
        _appearance = preference;
        _prefersDark = preference?.PrefersDark ?? false;
        if (_appearance is not null) _appearance.PrefersDarkChanged += OnPrefersDarkChanged;
        Apply(Global.setting.theme);
    }

    private static void OnPrefersDarkChanged(bool prefersDark)
    {
        _prefersDark = prefersDark;
        if (Configured == System)
            Apply(Global.setting.theme);
    }

    /// <summary>更新全局 Arc 主题状态、所有 UIRoot 的 data-theme 以及原生窗口主题。</summary>
    public static void Apply(string? theme)
    {
        var mode = Resolve(theme);
        ArcTheme.Apply(t =>
        {
            if (mode == Dark) t.Dark();
            else t.Light();
        });
        ApplyToRoots(mode);
        WindowThemeChanged?.Invoke(ToWindowTheme(theme));
    }

    /// <summary>
    /// 挂载单个 UIRoot（ArcTheme.Attach 幂等），写入 data-theme 并登记弱引用，
    /// 使随后 ThemeService.Apply 切换时主窗口与模态对话框保持一致。
    /// </summary>
    public static void ApplyToRoot(UIRoot? root, string? theme = null)
    {
        if (root is null) return;
        var mode = Resolve(theme ?? Global.setting.theme);
        ArcTheme.Attach(root);
        root.RootElement.SetAttributeOverride("data-theme", mode);
        lock (RootsLock)
        {
            PruneDeadRootsLocked();
            if (!Roots.Any(r => r.TryGetTarget(out var existing) && ReferenceEquals(existing, root)))
                Roots.Add(new WeakReference<UIRoot>(root));
        }
    }

    private static void ApplyToRoots(string mode)
    {
        // 在锁内仅取快照，避免在持锁期间触发 UI 属性变更回调。
        UIRoot[] snapshot;
        lock (RootsLock)
        {
            PruneDeadRootsLocked();
            snapshot = Roots
                .Select(r => r.TryGetTarget(out var target) ? target : null)
                .OfType<UIRoot>()
                .ToArray();
        }
        foreach (var root in snapshot)
            root.RootElement.SetAttributeOverride("data-theme", mode);
    }

    private static void PruneDeadRootsLocked()
        => Roots.RemoveAll(r => !r.TryGetTarget(out _));
}
