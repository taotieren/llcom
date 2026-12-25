using System.Globalization;
using Llcom.Arc.Models;

namespace Llcom.Arc.Services;

/// <summary>
/// 状态栏计数与自定义波特率的纯逻辑。
/// 刻意不引用任何串口对象：端口已打开时修改 SerialPort.PortName 会崩溃，
/// 本类只负责解析/写入 setting.baudRate，持久化由调用方 Save()。
/// 供 StatusBar 直接调用，并在 StatusBarTests 中脱离 UI 单测。
/// </summary>
public static class StatusCounterService
{
    public const int MinBaudRate = 1;
    public const int MaxBaudRate = 10_000_000;

    /// <summary>只清已发送计数，不影响已接收计数。</summary>
    public static void ClearSent(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SentCount = 0;
    }

    /// <summary>只清已接收计数，不影响已发送计数。</summary>
    public static void ClearReceived(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ReceivedCount = 0;
    }

    /// <summary>解析十进制波特率文本，拒绝空值、非数字及越界值。</summary>
    public static bool TryParseBaudRate(string? text, out int baudRate)
    {
        baudRate = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return false;
        if (value < MinBaudRate || value > MaxBaudRate) return false;
        baudRate = value;
        return true;
    }

    /// <summary>
    /// 解析并写入自定义波特率；只改 setting.baudRate，
    /// 不触碰端口名、不重开串口。Save() 由调用方执行，保持本类无文件 IO。
    /// </summary>
    public static bool ApplyCustomBaudRate(Settings settings, string? text, out int baudRate)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!TryParseBaudRate(text, out baudRate)) return false;
        settings.baudRate = baudRate;
        return true;
    }
}
