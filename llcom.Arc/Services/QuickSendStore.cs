using System.Text;
using System.Text.RegularExpressions;
using Llcom.Arc.Models;
using Newtonsoft.Json;

namespace Llcom.Arc.Services;

/// <summary>
/// 快捷发送数据的导入导出。JSON 格式与当前主项目一致；SSCOM 解析规则也来自当前主项目。
/// </summary>
public static class QuickSendStore
{
    public static string ExportJson(IEnumerable<ToSendData> items) =>
        JsonConvert.SerializeObject(items.ToList(), Formatting.Indented);

    public static List<ToSendData> ImportJson(string json)
    {
        var list = JsonConvert.DeserializeObject<List<ToSendData>>(json) ?? new List<ToSendData>();
        Normalize(list);
        return list;
    }

    public static List<ToSendData> ImportSscom(string path)
    {
        var result = new List<ToSendData>();
        var lines = File.ReadAllLines(path, Encoding.GetEncoding("GB2312"));
        var title = new Regex(@"N1\d\d=\d*,", RegexOptions.Compiled);
        for (var i = 0; i < lines.Length; i++)
        {
            try
            {
                if (!title.IsMatch(lines[i])) continue;
                var parts = lines[i].Split(',');
                var commit = parts.Length > 1
                    ? parts[1].Replace(((char)2).ToString(), ",")
                    : "";
                if (string.IsNullOrWhiteSpace(commit)) commit = "发送";

                var next = lines[i + 1];
                var dot = next.IndexOf(',');
                if (dot <= 0) continue;
                var hex = next.Substring(dot - 1, 1) == "H";
                var text = next.Substring(dot + 1).Replace(((char)2).ToString(), ",");
                if (string.IsNullOrWhiteSpace(text)) continue;

                result.Add(new ToSendData
                {
                    commit = commit,
                    hex = hex,
                    text = text,
                });
            }
            catch
            {
                // 单行格式错误不影响其它条目。
            }
        }
        Normalize(result);
        return result;
    }

    private static void Normalize(List<ToSendData> list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            list[i].id = i + 1;
            list[i].text ??= "";
            list[i].commit ??= $"Item {i + 1}";
        }
    }
}
