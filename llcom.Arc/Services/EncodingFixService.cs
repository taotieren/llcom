using System.Text;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧 UI“乱码修复”工具：把文本按编码对组合往返转换。
/// </summary>
public static class EncodingFixService
{
    static EncodingFixService()
    {
        // 与 Tools/Global.cs 一致：确保 GBK/Big5/Shift_JIS 等代码页在服务独立调用时也可用。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static IReadOnlyList<string> Encodings { get; } = new[]
    {
        "UTF-8",
        "GBK",
        "windows-1252",
        "Big5",
        "Shift_JIS",
        "iso-8859-1",
    };

    /// <summary>
    /// 单条候选结果：把输入按 <see cref="From"/> 编码还原为字节，再按 <see cref="Target"/> 解码。
    /// 对应旧 UI EncodingFixPage.xaml.cs:53-58 中 raw=Target、target=From 的一行。
    /// </summary>
    public sealed record EncodingFixCandidate(string From, string Target, string Result)
    {
        /// <summary>旧 UI 列表第一列（raw）展示的解码编码。</summary>
        public string Raw => Target;

        /// <summary>旧 UI 列表的编码对标签。</summary>
        public string Pair => $"{From} → {Target}";
    }

    public static string Apply(string input, string from, string target)
    {
        var fromEncoding = Encoding.GetEncoding(from);
        var targetEncoding = Encoding.GetEncoding(target);
        return targetEncoding.GetString(fromEncoding.GetBytes(input));
    }

    /// <summary>
    /// 枚举旧 UI 的 6×6 去对角共 30 组编码对，过滤转换抛异常或结果为空的候选。
    /// 顺序与旧 UI 一致：外层为解码编码（旧 UI raw 列），内层为字节编码（旧 UI target 列）。
    /// </summary>
    public static IReadOnlyList<EncodingFixCandidate> BuildCandidates(string input)
    {
        if (string.IsNullOrEmpty(input))
            return Array.Empty<EncodingFixCandidate>();

        var candidates = new List<EncodingFixCandidate>();
        foreach (var target in Encodings)
        {
            foreach (var from in Encodings)
            {
                if (string.Equals(from, target, StringComparison.OrdinalIgnoreCase))
                    continue;

                string result;
                try
                {
                    result = Apply(input, from, target);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(result))
                    continue;

                candidates.Add(new EncodingFixCandidate(from, target, result));
            }
        }

        return candidates;
    }
}
