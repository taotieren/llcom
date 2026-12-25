using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Ports;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Llcom.Arc.Services;

/// <summary>裸端口名（与 SerialPort.PortName 一致）及用于下拉显示的友好名称。</summary>
public sealed record SerialPortInfo(string Name, string DisplayName);

/// <summary>
/// 跨平台串口枚举抽象。后续页面只依赖此接口，避免把 Windows 的 COM 端口假设写进 UI。
/// </summary>
public interface ISerialPortCatalog
{
    IReadOnlyList<string> ListPorts();
    IReadOnlyList<SerialPortInfo> ListPortDetails();
}

public sealed class SerialPortCatalog : ISerialPortCatalog
{
    private const string LinuxByidDir = "/dev/serial/by-id";
    private static readonly Regex ComCaptionPattern = new(@"\((COM\d+)\)", RegexOptions.Compiled);

    public IReadOnlyList<string> ListPorts() => GetPortDetails().Select(p => p.Name).ToArray();

    public IReadOnlyList<SerialPortInfo> ListPortDetails() => GetPortDetails();

    /// <summary>平台统一的端口名比较器：Windows 忽略大小写，Unix 规范化后再按 Ordinal 比较。</summary>
    public static StringComparer PortNameComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// 平台无关端口名规范化：Unix 把存在的设备路径（自动补全 /dev/ 前缀）解析到符号链接最终目标，
    /// Windows 保留原值并由 PortNameComparer 忽略大小写。返回值仅用于比较/去重，
    /// 不替代用户显式指定或枚举得到的打开路径（/dev/serial/by-id 稳定路径仍按原值交给 SerialPort.Open）。
    /// </summary>
    public static string NormalizePortName(string port)
    {
        if (string.IsNullOrWhiteSpace(port)) return port;
        if (OperatingSystem.IsWindows()) return port;

        var candidate = ToUnixDevicePath(port);
        try
        {
            if (File.Exists(candidate))
            {
                var target = File.ResolveLinkTarget(candidate, returnFinalTarget: true);
                return target is null ? Path.GetFullPath(candidate) : Path.GetFullPath(target.FullName);
            }
            // 断链符号链接仍可解析出最终目标，便于与枚举列表一致地判定。
            var brokenTarget = File.ResolveLinkTarget(candidate, returnFinalTarget: false);
            if (brokenTarget is not null) return Path.GetFullPath(brokenTarget.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 权限不足或非法路径时退回原值，交由 SerialPort.Open 报出真实错误。
        }
        return port;
    }

    private static string ToUnixDevicePath(string port)
    {
        if (Path.IsPathRooted(port)) return port;
        var devPath = "/dev/" + port.TrimStart('/');
        return File.Exists(devPath) || HasLinkTarget(devPath) ? devPath : port;
    }

    private static bool HasLinkTarget(string path)
    {
        try { return File.ResolveLinkTarget(path, returnFinalTarget: false) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>统一端口名比较：规范化后按平台比较器判定是否指向同一端口。</summary>
    public static bool PortNamesEqual(string? left, string? right)
    {
        if (left is null || right is null) return ReferenceEquals(left, right);
        return PortNameComparer.Equals(NormalizePortName(left), NormalizePortName(right));
    }

    /// <summary>统一端口列表命中判定，供自动重连、占用判定与选择解析复用。</summary>
    public static bool ContainsPort(IEnumerable<string> ports, string port)
    {
        if (string.IsNullOrWhiteSpace(port)) return false;
        var normalized = NormalizePortName(port);
        return ports.Any(p => PortNameComparer.Equals(NormalizePortName(p), normalized));
    }

    /// <summary>
    /// 按给定裸端口名顺序生成显示项；Windows 下用 WMI Caption 补齐友好名，
    /// Linux 的 /dev/serial/by-id 稳定路径附带解析后的真实设备节点，其余回退为裸名。
    /// </summary>
    public static SerialPortInfo[] DescribePorts(IEnumerable<string> ports)
    {
        var names = ports.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        var friendly = QueryWmiFriendlyNames();
        return names
            .Select(name => new SerialPortInfo(name,
                friendly.TryGetValue(name, out var display) ? display : FormatUnixDisplayName(name)))
            .ToArray();
    }

    private static string FormatUnixDisplayName(string name)
    {
        if (OperatingSystem.IsLinux() && name.StartsWith("/dev/serial/by-id/", StringComparison.Ordinal))
        {
            var leaf = Path.GetFileName(name).Replace('_', ' ');
            var resolved = NormalizePortName(name);
            return string.Equals(resolved, name, StringComparison.Ordinal)
                ? leaf
                : $"{leaf} ({resolved})";
        }
        return name;
    }

    /// <summary>macOS 排序：优先 cu.*（拨出设备，不依赖 DCD），再 tty.*（拨入设备），其余随后；同组保持原顺序。</summary>
    public static string[] SortMacOsPorts(IEnumerable<string> ports) =>
        ports.Select((name, index) => (Name: name, Index: index, Rank: MacOsPortRank(name)))
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Index)
            .Select(x => x.Name)
            .ToArray();

    private static int MacOsPortRank(string name)
    {
        var leaf = name.StartsWith("/dev/", StringComparison.Ordinal) ? name[5..] : name;
        if (leaf.StartsWith("cu.", StringComparison.Ordinal)) return 0;
        if (leaf.StartsWith("tty.", StringComparison.Ordinal)) return 1;
        return 2;
    }

    /// <summary>
    /// 枚举平台适配后的端口详情：Linux 附加 /dev/serial/by-id 稳定路径（Name 可直接打开，
    /// DisplayName 友好），macOS 优先 cu.* 再 tty.*；其余保持 SerialPort.GetPortNames 顺序。
    /// </summary>
    private static SerialPortInfo[] GetPortDetails()
    {
        string[] raw;
        try { raw = SerialPort.GetPortNames(); }
        catch { raw = Array.Empty<string>(); }

        var names = new List<string>();
        var seen = new HashSet<string>(PortNameComparer);
        foreach (var name in raw)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (seen.Add(NormalizePortName(name))) names.Add(name);
        }

        if (OperatingSystem.IsLinux()) AppendLinuxByidPorts(names);
        if (OperatingSystem.IsMacOS())
            return SortMacOsPorts(names).Select(name => new SerialPortInfo(name, name)).ToArray();
        return DescribePorts(names);
    }

    private static void AppendLinuxByidPorts(List<string> names)
    {
        string[] links;
        try
        {
            if (!Directory.Exists(LinuxByidDir)) return;
            links = Directory.GetFiles(LinuxByidDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var link in links.OrderBy(p => p, StringComparer.Ordinal))
        {
            // Name 保留可打开的稳定路径；只附加确实解析到 /dev 设备节点的符号链接，断链不列出。
            if (!File.Exists(link)) continue;
            var resolved = NormalizePortName(link);
            if (string.Equals(resolved, link, StringComparison.Ordinal)) continue;
            if (!resolved.StartsWith("/dev/", StringComparison.Ordinal)) continue;
            if (!names.Contains(link, StringComparer.Ordinal)) names.Add(link);
        }
    }

    private static Dictionary<string, string> QueryWmiFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 对齐旧 UI MainWindow.xaml.cs:359-425 的 WMI Win32_PnPEntity Caption 查询
        // （如 "USB-SERIAL CH340 (COM3)"）。固定查询字符串，无用户输入拼接。
        // 使用 Windows 内置 WMI COM 自动化对象，避免为跨平台 net11.0 引入 System.Management 包；
        // 非 Windows 运行时与任何 WMI 异常均回退裸 COM 名。
        if (!OperatingSystem.IsWindows()) return result;

        const string wql = "SELECT * FROM Win32_PnPEntity";
        object? locator = null;
        object? services = null;
        object? entities = null;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) return result;
            locator = Activator.CreateInstance(locatorType);
            services = locatorType.InvokeMember("ConnectServer",
                BindingFlags.InvokeMethod, null, locator,
                new object?[] { ".", "root\\CIMV2", null, null, null, null, null, null });
            if (services is null) return result;
            entities = services.GetType().InvokeMember("ExecQuery",
                BindingFlags.InvokeMethod, null, services,
                new object?[] { wql, "WQL", 16 /* wbemFlagReturnImmediately */ });
            if (entities is not IEnumerable collection) return result;

            foreach (var entity in collection)
            {
                if (entity is null) continue;
                try
                {
                    var caption = entity.GetType().InvokeMember("Caption",
                        BindingFlags.GetProperty, null, entity, null)?.ToString();
                    if (string.IsNullOrEmpty(caption)) continue;
                    var match = ComCaptionPattern.Match(caption);
                    if (match.Success && !result.ContainsKey(match.Groups[1].Value))
                        result[match.Groups[1].Value] = caption;
                }
                catch
                {
                    // 单个 WMI 项读取失败时忽略，继续枚举其余项。
                }
                finally
                {
                    ReleaseCom(entity);
                }
            }
        }
        catch
        {
            // WMI 不可用或无权限时回退裸 COM 名。
            result.Clear();
        }
        finally
        {
            ReleaseCom(entities);
            ReleaseCom(services);
            ReleaseCom(locator);
        }
        return result;
    }

    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility",
        Justification = "仅在 OperatingSystem.IsWindows() 分支内调用")]
    private static void ReleaseCom(object? instance)
    {
        if (instance is null) return;
        try
        {
            if (System.Runtime.InteropServices.Marshal.IsComObject(instance))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(instance);
        }
        catch { }
    }
}
