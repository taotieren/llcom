using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.InteropServices;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧版“串口监听”能力的可用性等级。刻意不提供“可用/已启用”状态：
/// 本构建没有接入 serial_monitor.dll 的原生 P/Invoke，不能假装拥有捕获进程串口数据的能力。
/// </summary>
public enum SerialMonitorAvailability
{
    /// <summary>平台或架构不满足旧版 Windows/x86 原生插件的前提。</summary>
    UnsupportedPlatform,

    /// <summary>Windows/x86 成立但未找到 serial_monitor.dll。</summary>
    NativeDllMissing,

    /// <summary>Windows/x86 且 DLL 存在，但本构建未启用原生调用；只能列出只读的进程/串口预览。</summary>
    NativeCallsNotEnabled,
}

/// <summary>
/// 纯数据结构，便于在不同平台/架构/DLL 组合下测试判定逻辑，而不依赖真实宿主环境。
/// </summary>
public sealed record SerialMonitorEnvironment(
    bool IsWindows,
    Architecture Architecture,
    bool NativeDllPresent,
    bool NativeCallsEnabled,
    string PlatformName);

/// <summary>
/// 页面展示所需的完整状态。文案为 fallback（不修改语言文件），中英并列以便两种语言界面都能读懂。
/// </summary>
public sealed record SerialMonitorStatus(
    SerialMonitorAvailability Availability,
    string PlatformName,
    Architecture Architecture,
    bool IsWindows,
    bool NativeDllPresent,
    bool NativeCallsEnabled,
    string Summary,
    string Reason,
    string Suggestion)
{
    /// <summary>只有“DLL 存在且平台符合”时才允许展示进程/COM 列表，其余情况不展示以免误导。</summary>
    public bool CanEnumerate => Availability == SerialMonitorAvailability.NativeCallsNotEnabled;
}

/// <summary>
/// 串口监听平台能力检测与只读枚举。
///
/// 语义来源：旧 UI 的 Pages/SerialMonitorPage.xaml.cs 通过
/// [DllImport("serial_monitor.dll")] MonitorComm/UnMonitorComm 捕获指定进程的 COM 收发，
/// 且在加载失败时提示“不兼容 x64 版本，需自行编译 32 位 x86 版本”。
/// 跨平台新 UI 不引用该 DLL，也不声明这些 P/Invoke，因此这里只做诚实的能力探测与提示。
/// </summary>
public static class SerialMonitorService
{
    public const string NativeLibraryName = "serial_monitor.dll";

    /// <summary>
    /// 此构建刻意不接 native P/Invoke。保持为常量，避免任何页面误以为监听已启用。
    /// </summary>
    private const bool NativeCallsEnabledInThisBuild = false;

    /// <summary>基于真实宿主环境生成状态。</summary>
    public static SerialMonitorStatus Detect()
    {
        var environment = new SerialMonitorEnvironment(
            OperatingSystem.IsWindows(),
            RuntimeInformation.ProcessArchitecture,
            FindNativeLibrary() is not null,
            NativeCallsEnabledInThisBuild,
            PlatformInfo.Current);

        return Evaluate(environment);
    }

    /// <summary>
    /// 纯判定函数：给定环境输入即可覆盖所有分支，便于单元测试与多场景交叉验证。
    /// </summary>
    public static SerialMonitorStatus Evaluate(SerialMonitorEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var isX86 = environment.Architecture == Architecture.X86;

        SerialMonitorAvailability availability;
        string summary;
        string reason;
        string suggestion;
        const string fallbackAdvice =
            "替代建议：使用普通串口页打开端口并查看收发数据，并在设置中开启自动重连。" +
            " Alternative: use the Serial page to watch traffic and enable auto reconnect in Settings.";

        if (!environment.IsWindows)
        {
            availability = SerialMonitorAvailability.UnsupportedPlatform;
            summary = "串口监听不可用 / Serial Monitor unavailable";
            reason = $"当前平台 {environment.PlatformName} 不支持旧版 Windows/x86 原生监听插件；" +
                     $"该插件依赖 serial_monitor.dll。 The legacy native monitor requires Windows/x86 " +
                     $"and serial_monitor.dll; current platform is {environment.PlatformName}.";
            suggestion = fallbackAdvice;
        }
        else if (!isX86)
        {
            availability = SerialMonitorAvailability.UnsupportedPlatform;
            summary = "串口监听不可用 / Serial Monitor unavailable";
            reason = $"原生监听插件仅兼容 x86 进程，当前架构为 {environment.Architecture}；" +
                     $"旧版 x64 构建同样不兼容。 The native monitor only works with x86 processes; " +
                     $"current architecture is {environment.Architecture}.";
            suggestion = fallbackAdvice;
        }
        else if (!environment.NativeDllPresent)
        {
            availability = SerialMonitorAvailability.NativeDllMissing;
            summary = "缺少原生插件 / Native plugin missing";
            reason = $"未找到 {NativeLibraryName}，无法启动原生监听。 " +
                     $"{NativeLibraryName} was not found, so the native monitor cannot start.";
            suggestion = fallbackAdvice;
        }
        else
        {
            availability = SerialMonitorAvailability.NativeCallsNotEnabled;
            summary = "当前构建未启用 / Native monitor not enabled in this build";
            reason = "已检测到 Windows x86 与 serial_monitor.dll，但当前构建未启用对该 DLL 的原生调用，" +
                     "不会捕获任何进程的串口数据。 Windows x86 and serial_monitor.dll were detected, but this " +
                     "build does not wire up the native calls, so no process serial traffic will be captured.";
            suggestion = "下方仅列出可只读探测的进程与 COM 串口预览，没有开始/停止监听按钮。" + fallbackAdvice;
        }

        return new SerialMonitorStatus(
            availability,
            environment.PlatformName,
            environment.Architecture,
            environment.IsWindows,
            environment.NativeDllPresent,
            environment.NativeCallsEnabled,
            summary,
            reason,
            suggestion);
    }

    /// <summary>
    /// 在已知的应用目录中探测 DLL，避免依赖用户输入的路径。
    /// </summary>
    public static string? FindNativeLibrary()
    {
        // 单文件发布下程序集 Location 恒为空并触发 IL3000，统一以 AppContext.BaseDirectory
        // 作为探测基准；Global.AppPath 与之同源，按规范化路径去重避免重复探测。
        var directories = new[] { AppContext.BaseDirectory, Global.AppPath };
        var probed = new HashSet<string>(
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);

        foreach (var directory in directories)
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                var normalized = Path.GetFullPath(directory).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!probed.Add(normalized)) continue;

                var candidate = Path.Combine(directory, NativeLibraryName);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // 探测失败等同于“未找到”，不要因为单个目录不可访问而崩溃。
            }
        }

        return null;
    }

    /// <summary>
    /// 只读枚举进程，格式与旧 UI 一致：进程名[PID]。
    /// 仅在 CanEnumerate 为 true 的页面分支调用，且对单个进程读取失败做容错。
    /// </summary>
    public static IReadOnlyList<string> ListProcesses()
    {
        var names = new List<string>();
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    names.Add($"{process.ProcessName}[{process.Id}]");
                }
                catch
                {
                    // 进程可能已退出，跳过该项。
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            return Array.Empty<string>();
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>
    /// 只读枚举串口，沿用旧 UI 的 COM 前缀过滤，避免在非 Windows 上误报。
    /// </summary>
    public static IReadOnlyList<string> ListSerialPorts()
    {
        try
        {
            return SerialPort.GetPortNames()
                .Where(port => port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                .OrderBy(port => port, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
