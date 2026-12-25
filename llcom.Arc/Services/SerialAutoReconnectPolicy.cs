namespace Llcom.Arc.Services;

/// <summary>
/// 串口自动重连判定。语义来自当前主项目：
/// 用户未主动关闭、设置开启、端口未打开、目标端口仍在系统中。
/// </summary>
public static class SerialAutoReconnectPolicy
{
    public static bool ShouldReconnect(
        bool userClosed,
        bool autoReconnect,
        bool isOpen,
        string desiredPort,
        IEnumerable<string> availablePorts)
    {
        if (userClosed || !autoReconnect || isOpen) return false;
        if (string.IsNullOrWhiteSpace(desiredPort)) return false;
        return SerialPortCatalog.ContainsPort(availablePorts, desiredPort);
    }
}
