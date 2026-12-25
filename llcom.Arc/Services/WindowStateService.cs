using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;

namespace Llcom.Arc.Services;

/// <summary>
/// 运行时窗口状态控制，以及窗口位置/尺寸的恢复与持久化。
/// </summary>
public static class WindowStateService
{
    /// <summary>配置缺失或无效时使用的默认窗口尺寸，与原 WPF 版本一致。</summary>
    public const double DefaultWidth = 1100;
    public const double DefaultHeight = 720;

    /// <summary>
    /// 主窗口最小尺寸：与 MainPage 左侧工作区 420px + 右侧工具面板 360px 的保底宽度对齐，
    /// 同时作为 ConfigureMainWindow 的 MinWidth/MinHeight，避免 Wayland/GNOME/KWin 下被缩到裁切控件。
    /// </summary>
    public const double MinWidth = 800;
    public const double MinHeight = 560;

    // 小于该尺寸或超过该尺寸的值视为损坏数据；屏幕物理尺寸不会超过 32767。
    // 该下限仅用于历史配置数值合法性校验，主窗口实际尺寸下限由 MinWidth/MinHeight 约束。
    private const double MinDimension = 100;
    private const double MaxDimension = 32767;
    private const double MaxCoordinate = 100000;

    // 判定“可见且可拖回”的最低交集：至少 200x120 逻辑像素且不小于窗口宽高的一半。
    private const double MinVisibleWidth = 200;
    private const double MinVisibleHeight = 120;
    private const double MinVisibleFraction = 0.5;

    /// <summary>经屏幕边界与 DPI 校验后的启动布局。</summary>
    public readonly record struct RestorePlacement(
        AwAUI.Size Size, AwAUI.Point? Position, WindowStartupLocation StartupLocation);

    /// <summary>
    /// 运行时切换置顶状态（保持原有行为）。
    /// </summary>
    public static void ApplyTopmost(Component component, bool topmost)
    {
        var window = component.Root?.Platform.Owner;
        if (window is null) return;
        window.Topmost = topmost;
    }

    /// <summary>
    /// 从配置读取启动尺寸。任何无效值都回退到 1100x720。
    /// </summary>
    public static AwAUI.Size GetRestoreSize(Settings setting)
    {
        if (setting is null) return DefaultSize();
        return IsValidDimension(setting.windowWidth) && IsValidDimension(setting.windowHeight)
            ? new AwAUI.Size((float)setting.windowWidth, (float)setting.windowHeight)
            : DefaultSize();
    }

    /// <summary>
    /// 从配置读取启动位置。未保存（0,0）或数值无效时返回 null，交给平台默认定位。
    /// </summary>
    public static AwAUI.Point? GetRestorePosition(Settings setting)
    {
        if (setting is null) return null;
        var x = setting.windowLeft;
        var y = setting.windowTop;
        if (!IsValidCoordinate(x) || !IsValidCoordinate(y)) return null;
        // (0,0) 是 Settings 的默认值，表示"从未保存过位置"，不应把窗口钉在左上角。
        if (Math.Abs(x) < double.Epsilon && Math.Abs(y) < double.Epsilon) return null;
        return new AwAUI.Point((float)x, (float)y);
    }

    /// <summary>
    /// 结合当前屏幕 WorkingArea（按 Scaling 换算后的逻辑坐标）校验保存的位置与尺寸：
    /// 与任一工作区有足够交集时夹取到该工作区；否则回退 CenterScreen 并夹取尺寸。
    /// 解决外接屏断开、切小屏或系统 DPI 变化后窗口完全离屏无法拖回的问题。
    /// (0,0) 仍保持“从未保存”语义（GetRestorePosition 返回 null → CenterScreen）。
    /// </summary>
    public static RestorePlacement ResolveRestorePlacement(Settings setting, Screens? screens)
    {
        var desired = GetRestoreSize(setting);
        var width = Math.Max(desired.Width, MinWidth);
        var height = Math.Max(desired.Height, MinHeight);
        var position = GetRestorePosition(setting);
        var areas = GetLogicalWorkingAreas(screens);

        if (areas.Count == 0)
        {
            // 无屏幕信息（如测试桩）：保留历史数值行为，不凭空改动调用方位置语义。
            return position.HasValue
                ? new RestorePlacement(new AwAUI.Size((float)width, (float)height), position, WindowStartupLocation.Manual)
                : new RestorePlacement(new AwAUI.Size((float)width, (float)height), null, WindowStartupLocation.CenterScreen);
        }

        if (position.HasValue)
        {
            var candidate = new AwAUI.Rect(position.Value.X, position.Value.Y, (float)width, (float)height);
            // 与 WindowBoundsPersistence.ClampToScreens 一致：优先交集最大的工作区（跨屏时更贴近用户意图）。
            var best = areas
                .Where(area => HasEnoughIntersection(candidate, area))
                .OrderByDescending(area => VisibleArea(candidate, area))
                .FirstOrDefault();
            if (best.Width > 0 && best.Height > 0)
            {
                var size = FitWithin(best, width, height);
                var clamped = ClampPosition(position.Value, size, best);
                return new RestorePlacement(size, clamped, WindowStartupLocation.Manual);
            }
        }

        // 足够交集不存在：回退居中，并把尺寸限制在主工作区（主屏缺失时取面积最大者）。
        var fallback = PrimaryOrLargest(areas, screens);
        return new RestorePlacement(FitWithin(fallback, width, height), null, WindowStartupLocation.CenterScreen);
    }

    /// <summary>
    /// 校验并用给定的位置/尺寸更新配置（不写盘，便于测试）。
    /// </summary>
    /// <returns>数值有效并已写入时返回 true；否则配置保持不变并返回 false。</returns>
    public static bool TryUpdatePlacement(Settings setting, double left, double top, double width, double height)
    {
        if (setting is null) return false;
        if (!IsValidCoordinate(left) || !IsValidCoordinate(top)) return false;
        if (!IsValidDimension(width) || !IsValidDimension(height)) return false;

        setting.windowLeft = left;
        setting.windowTop = top;
        setting.windowWidth = width;
        setting.windowHeight = height;
        return true;
    }

    /// <summary>
    /// 从 AwAUI 窗口读取当前位置与尺寸并写入配置，立即持久化。
    /// 窗口关闭过程中的状态读取失败不能影响退出，因此这里吞掉异常。
    /// </summary>
    public static bool SavePlacement(Window? window, Settings? setting)
    {
        if (window is null || setting is null) return false;
        try
        {
            var position = window.Position;
            var size = window.ClientSize;
            if (!TryUpdatePlacement(setting, position.X, position.Y, size.Width, size.Height)) return false;
            setting.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AwAUI.Size DefaultSize() => new((float)DefaultWidth, (float)DefaultHeight);

    private static bool IsValidDimension(double value) =>
        double.IsFinite(value) && value >= MinDimension && value <= MaxDimension;

    private static bool IsValidCoordinate(double value) =>
        double.IsFinite(value) && Math.Abs(value) <= MaxCoordinate;

    /// <summary>
    /// 收集当前所有屏幕的逻辑 WorkingArea。AwAUI 0.3.3 的 X11/Wayland 后端已按 Scaling
    /// 将 WorkingArea 折算为逻辑坐标（与 WindowOptions.Position/Size 同单位）；
    /// 若自定义后端仍返回物理像素（WorkingArea 大于 Bounds），则按 Scaling 补折算，
    /// 避免 DPI 缩放下重复换算或误判。
    /// </summary>
    private static List<AwAUI.Rect> GetLogicalWorkingAreas(Screens? screens)
    {
        var areas = new List<AwAUI.Rect>();
        if (screens is null || !screens.IsSupported) return areas;

        var candidates = screens.All is { Count: > 0 } all
            ? (IEnumerable<Screen>)all
            : screens.Primary is { } primary ? new[] { primary } : Array.Empty<Screen>();

        foreach (var screen in candidates)
        {
            var area = LogicalWorkingArea(screen);
            if (area.IsFinite && area.Width > 0 && area.Height > 0)
                areas.Add(area);
        }
        return areas;
    }

    private static AwAUI.Rect LogicalWorkingArea(Screen screen)
    {
        var area = screen.WorkingArea;
        var scaling = screen.Scaling;
        var bounds = screen.Bounds;
        if (double.IsFinite(scaling) && scaling > 1 &&
            bounds.Width > 0 && bounds.Height > 0 &&
            (area.Width > bounds.Width * 1.01f || area.Height > bounds.Height * 1.01f))
        {
            var factor = (float)scaling;
            return new AwAUI.Rect(area.X / factor, area.Y / factor, area.Width / factor, area.Height / factor);
        }
        return area;
    }

    private static bool HasEnoughIntersection(AwAUI.Rect candidate, AwAUI.Rect area)
    {
        var visible = candidate.Intersect(area);
        return visible.Width >= Math.Min(MinVisibleWidth, candidate.Width * MinVisibleFraction) &&
               visible.Height >= Math.Min(MinVisibleHeight, candidate.Height * MinVisibleFraction);
    }

    private static double VisibleArea(AwAUI.Rect candidate, AwAUI.Rect area)
    {
        var visible = candidate.Intersect(area);
        return (double)visible.Width * visible.Height;
    }

    private static AwAUI.Size FitWithin(AwAUI.Rect area, double width, double height)
    {
        // 工作区比主窗口最小尺寸还小时，以工作区为准，保证窗口仍落在屏幕内。
        var minWidth = Math.Min(MinWidth, area.Width);
        var minHeight = Math.Min(MinHeight, area.Height);
        return new AwAUI.Size(
            (float)Math.Clamp(width, minWidth, area.Width),
            (float)Math.Clamp(height, minHeight, area.Height));
    }

    private static AwAUI.Point ClampPosition(AwAUI.Point position, AwAUI.Size size, AwAUI.Rect area)
    {
        // 等价于 WindowBoundsPersistence.ClampToScreens 在选定单工作区上的夹取行为。
        var x = Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - size.Width));
        var y = Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
        return new AwAUI.Point((float)x, (float)y);
    }

    private static AwAUI.Rect PrimaryOrLargest(List<AwAUI.Rect> areas, Screens? screens)
    {
        if (screens?.Primary is { } primary)
        {
            var primaryArea = LogicalWorkingArea(primary);
            if (primaryArea.IsFinite && primaryArea.Width > 0 && primaryArea.Height > 0 &&
                areas.Contains(primaryArea))
                return primaryArea;
        }
        return areas.OrderByDescending(a => (double)a.Width * a.Height).First();
    }
}
