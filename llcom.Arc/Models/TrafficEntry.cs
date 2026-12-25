namespace Llcom.Arc.Models;

/// <summary>
/// 数据监控区的一条收发记录。
/// </summary>
public sealed record TrafficEntry(
    DateTime Time,
    bool Send,
    string Title,
    string Text,
    string Hex,
    byte[] Data,
    bool IsRaw = false);
