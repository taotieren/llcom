using System.Globalization;
using System.Text;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 数据区文本格式化。对齐旧 UI Global.Byte2String / Byte2Readable：
/// 显示与保存统一走 FormatReadable；仅在 UTF8 (65001) 且 EnableSymbol 时输出 ␀-␟ 符号，
/// 其余情况过滤 NUL 字节后按目标编码解码。
/// </summary>
public static class TrafficFormatter
{
    /// <summary>
    /// 旧 UI DataShowPage.xaml.cs:213,237 的固定时间戳格式，显示与保存共用。
    /// </summary>
    public static string FormatTimestamp(DateTime time) =>
        time.ToString("[yyyy/MM/dd HH:mm:ss.fff]", CultureInfo.InvariantCulture);

    /// <summary>
    /// 数据区显示/保存的统一入口。委托 FormatReadable 以对齐旧 UI 的 Byte2Readable：
    /// DataPage.BuildDisplay、DataPage.BuildSaveText、TrafficTextBuilder.Build、DeviceState 均经此入口。
    /// </summary>
    public static string Format(byte[] data, bool enableSymbol) =>
        Format(data, enableSymbol, Global.GetEncoding());

    public static string Format(byte[] data, bool enableSymbol, Encoding encoding) =>
        FormatReadable(data, enableSymbol, encoding);

    /// <summary>
    /// 严格对齐旧 UI Global.Byte2Readable 的 Unicode 控制符可视化：
    /// 仅在 enableSymbol 且 UTF8 (65001) 下把 0x00-0x1F 映射为 ␀-␟、0x7F 映射为 ␡，
    /// CRLF 成对时先输出 ␍␊ 再保留原始 CRLF；其余情况按 Byte2String 过滤 NUL 后解码。
    /// </summary>
    public static string FormatReadable(byte[] data, bool enableSymbol) =>
        FormatReadable(data, enableSymbol, Global.GetEncoding());

    public static string FormatReadable(byte[] data, bool enableSymbol, Encoding encoding)
    {
        if (data == null || data.Length == 0) return "";
        if (!enableSymbol || encoding.CodePage != 65001)
            return encoding.GetString(data.Where(b => b != 0).ToArray());

        var bytes = new List<byte>(data.Length * 3);
        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            switch (b)
            {
                case 0x0D:
                    if (i < data.Length - 1 && data[i + 1] == 0x0A)
                    {
                        bytes.AddRange(Symbols[0x0D]);
                        bytes.AddRange(Symbols[0x0A]);
                        bytes.Add(0x0D);
                        bytes.Add(0x0A);
                        i++;
                    }
                    else
                    {
                        bytes.AddRange(Symbols[0x0D]);
                        bytes.Add(0x0D);
                    }
                    break;
                case 0x0A:
                case 0x09:
                    bytes.AddRange(Symbols[b]);
                    bytes.Add(b);
                    break;
                default:
                    if (b <= 0x1F)
                        bytes.AddRange(Symbols[b]);
                    else if (b == 0x7F)
                        bytes.AddRange(SymbolDel);
                    else
                        bytes.Add(b);
                    break;
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static readonly byte[][] Symbols = Enumerable.Range(0, 0x20)
        .Select(c => Encoding.UTF8.GetBytes(((char)(0x2400 + c)).ToString()))
        .ToArray();
    private static readonly byte[] SymbolDel = Encoding.UTF8.GetBytes("␡");
}

/// <summary>
/// HEX 发送入口容错清洗：对齐旧 UI Tools/Global.cs:494-505 Hex2Byte，
/// 过滤非十六进制字符、丢弃奇数尾位、不抛异常；并限制输入长度 ≤1MB 防 DoS。
/// HexCodec.Parse 的严格契约保持不变，清洗后再交给它解析。
/// </summary>
internal static class HexSendInput
{
    public const int MaxInputLength = 1024 * 1024;

    public static byte[] Parse(string? text) => HexCodec.Parse(Sanitize(text));

    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var input = text.Length > MaxInputLength ? text[..MaxInputLength] : text;
        var digits = new StringBuilder(input.Length);
        foreach (var c in input)
        {
            if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f'))
                digits.Append(c);
        }
        if (digits.Length % 2 != 0) digits.Length--;
        return digits.ToString();
    }
}
