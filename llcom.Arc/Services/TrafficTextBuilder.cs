using Llcom.Arc.Models;

namespace Llcom.Arc.Services;

/// <summary>
/// 数据区文本构建。旧 UI 的连续文本/分包列表与显示格式在这里统一实现。
/// </summary>
public static class TrafficTextBuilder
{
    public static string Build(
        IEnumerable<TrafficEntry> traffic,
        int mode,
        bool enableSymbol,
        bool continuous,
        string emptyText)
    {
        var entries = traffic.ToArray();
        if (entries.Length == 0) return emptyText;

        if (continuous)
        {
            return NormalizeDisplayText(string.Concat(entries.Reverse().Select(entry =>
                mode == 2
                    ? entry.Hex.Replace(" ", "")
                    : TrafficFormatter.Format(entry.Data, enableSymbol))));
        }

        var lines = new List<string>(entries.Length * 2);
        foreach (var entry in entries)
        {
            var direction = entry.Send ? "<-" : "->";
            var text = NormalizeDisplayText(TrafficFormatter.Format(entry.Data, enableSymbol));
            if (mode != 2)
                lines.Add($"{TrafficFormatter.FormatTimestamp(entry.Time)} {entry.Title} {direction} {text}");
            if (mode != 1)
                lines.Add($"    HEX: {entry.Hex}");
        }
        // 各行可读文本已单独规范化；此处不再对整体二次替换，避免行尾裸 CR 与分隔符 \n 组合成 CRLF 后被误删。
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 显示/保存文本换行与 TAB 规范化：CRLF -> LF、TAB 展开为固定 4 空格，
    /// 避免 monospace 下 Unix/Windows 断行与 TAB 列宽差异造成串口内容列错位。
    /// 仅作用于可读文本；HEX 内容不含 CR/LF/TAB，原始字节语义与 FormatReadable 均不变。
    /// 独立的 CR 字节（符号模式 ␍ 之后的原始 CR）保留以维持旧 UI 可视化与保存契约。
    /// </summary>
    public static string NormalizeDisplayText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\t", "    ", StringComparison.Ordinal);
    }
}
