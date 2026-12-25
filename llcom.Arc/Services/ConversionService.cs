using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧 UI“编码转换工具”的跨平台实现。
/// 输入输出统一使用 UTF-8 文本，算法与当前主项目 ConvertPage 一致。
/// 支持按任务列表顺序把上一步输出喂给下一步的组合转换链。
/// </summary>
public static class ConversionService
{
    public static IReadOnlyList<string> Names { get; } = new[]
    {
        "String to Hex(with space)",
        "String to Hex(without space)",
        "Hex to String",
        "String to Base64",
        "Base64 to String",
        "URL encode",
        "URL decode",
        "HTML encode",
        "HTML decode",
        "String to Unicode",
        "Unicode to String",
        "String to MD5 (Hex)",
        "String to SHA-1 (Hex)",
        "String to SHA-256 (Hex)",
        "String to SHA-512 (Hex)",
    };

    public static string Apply(string name, string input, Encoding encoding) =>
        encoding.GetString(ApplyBytes(name, encoding.GetBytes(input), encoding));

    /// <summary>
    /// 按任务列表顺序依次执行转换器，上一步输出作为下一步输入（文本入口）。
    /// 空任务列表时原样返回输入。
    /// </summary>
    public static string ApplyPipeline(IEnumerable<string> jobs, string input, Encoding encoding) =>
        encoding.GetString(ApplyPipeline(jobs, encoding.GetBytes(input), encoding));

    /// <summary>
    /// 按任务列表顺序依次执行转换器，上一步 byte[] 输出作为下一步输入（字节入口）。
    /// 与旧 UI ConvertPage.xaml.cs:42-52 的 DoConvert 一致，避免二进制步骤间被文本编解码破坏。
    /// </summary>
    public static byte[] ApplyPipeline(IEnumerable<string> jobs, byte[] input, Encoding encoding)
    {
        var current = input;
        foreach (var name in jobs)
            current = ApplyBytes(name, current, encoding);
        return current;
    }

    private static byte[] ApplyBytes(string name, byte[] bytes, Encoding encoding)
    {
        var text = encoding.GetString(bytes);
        return name switch
        {
            "String to Hex(with space)" => encoding.GetBytes(BitConverter.ToString(bytes).Replace("-", " ")),
            "String to Hex(without space)" => encoding.GetBytes(BitConverter.ToString(bytes).Replace("-", "")),
            "Hex to String" => HexCodec.Parse(text),
            "String to Base64" => encoding.GetBytes(Convert.ToBase64String(bytes)),
            "Base64 to String" => Convert.FromBase64String(text),
            "URL encode" => encoding.GetBytes(Uri.EscapeDataString(text)),
            "URL decode" => encoding.GetBytes(Uri.UnescapeDataString(text)),
            "HTML encode" => encoding.GetBytes(System.Net.WebUtility.HtmlEncode(text)),
            "HTML decode" => encoding.GetBytes(System.Net.WebUtility.HtmlDecode(text)),
            "String to Unicode" => encoding.GetBytes(ToUnicodeEscape(text)),
            "Unicode to String" => encoding.GetBytes(FromUnicodeEscape(text)),
            "String to MD5 (Hex)" => encoding.GetBytes(HashHex(MD5.HashData(bytes))),
            "String to SHA-1 (Hex)" => encoding.GetBytes(HashHex(SHA1.HashData(bytes))),
            "String to SHA-256 (Hex)" => encoding.GetBytes(HashHex(SHA256.HashData(bytes))),
            "String to SHA-512 (Hex)" => encoding.GetBytes(HashHex(SHA512.HashData(bytes))),
            _ => bytes,
        };
    }

    private static string HashHex(byte[] bytes) => Convert.ToHexString(bytes);

    private static string ToUnicodeEscape(string source)
    {
        var bytes = Encoding.Unicode.GetBytes(source);
        var builder = new StringBuilder();
        for (var i = 0; i < bytes.Length; i += 2)
            builder.AppendFormat("\\u{0}{1}", bytes[i + 1].ToString("x").PadLeft(2, '0'), bytes[i].ToString("x").PadLeft(2, '0'));
        return builder.ToString();
    }

    private static string FromUnicodeEscape(string source)
    {
        return Regex.Replace(source, @"\\u([0-9a-fA-F]{4})", match =>
            Convert.ToChar(Convert.ToUInt16(match.Result("$1"), 16)).ToString());
    }
}
