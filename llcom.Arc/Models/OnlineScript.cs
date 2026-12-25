using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Llcom.Arc.Models;

/// <summary>
/// 在线脚本条目，语义来自当前主项目 llcom/Model/OnlineScript.cs。
/// </summary>
public sealed class OnlineScript
{
    public string Author { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Version { get; set; }
    public string Note { get; set; } = "";
    public string Script { get; set; } = "";
    public string? Url { get; set; }

    public OnlineScript()
    {
    }

    public OnlineScript(string body)
    {
        body = body.Replace("\r", "");
        const string pattern =
            @"- *(?<author>.+?)\n" +
            @"- *(?<name>.+?)\n" +
            @"- *(?<description>.*?)\n" +
            @"- *(?<version>.+?)\n" +
            @"- *(?<note>.*?)\n" +
            @"\n*" +
            @"```lua\n(?<script>.+)\n```";

        var match = Regex.Match(body, pattern, RegexOptions.Singleline);
        if (!match.Success) throw new FormatException("can not match format");

        Author = match.Groups["author"].Value.Trim();
        Name = match.Groups["name"].Value.Trim();
        Description = match.Groups["description"].Value.Trim();
        var versionMatch = Regex.Match(match.Groups["version"].Value, @"\d+");
        Version = versionMatch.Success && int.TryParse(versionMatch.Value, out var version) ? version : 0;
        Note = match.Groups["note"].Value.Trim();
        Script = match.Groups["script"].Value;
    }

    /// <summary>
    /// 详情页持有独立副本，语义对齐旧 UI 逐字段赋值 ScriptNow。
    /// </summary>
    public OnlineScript Copy() => new()
    {
        Author = Author,
        Name = Name,
        Description = Description,
        Version = Version,
        Note = Note,
        Script = Script,
        Url = Url,
    };

    public override string ToString() => $"{Name} - {Version} {Author}\r\n{Description}";
}

/// <summary>
/// 一次 GraphQL 分页查询的解析结果：本页条目、下一页游标与是否还有下一页。
/// </summary>
public sealed record OnlineScriptPage(
    IReadOnlyList<OnlineScript> Scripts,
    string? EndCursor,
    bool HasNextPage);

/// <summary>
/// 在线脚本 GraphQL 分页的纯逻辑层：查询构造、JSON 解析与循环分页。
/// 网络访问通过 fetchPage 委托注入，便于完全离线测试。
/// </summary>
public static class OnlineScriptPaging
{
    public const int PageSize = 100;
    public const int MaxPages = 50;
    public const int MaxScripts = 5000;

    /// <summary>
    /// 构造 discussions 查询；after 为上一页 endCursor，首页传 null。
    /// </summary>
    public static string BuildQuery(string? after)
    {
        var afterArg = string.IsNullOrEmpty(after)
            ? ""
            : ", after: " + JsonConvert.ToString(after);
        return "query { repository(owner: \"chenxuuu\", name: \"llcom\") { "
             + "discussions(categoryId: \"DIC_kwDOCtNzks4CSz35\"" + afterArg + ", first: "
             + PageSize + ") { pageInfo { endCursor hasNextPage } nodes { body url } } } }";
    }

    /// <summary>
    /// 解析一页 GraphQL 响应；格式异常时返回空页，不抛出。
    /// </summary>
    public static OnlineScriptPage ParsePage(string json)
    {
        var scripts = new List<OnlineScript>();
        string? endCursor = null;
        var hasNextPage = false;
        try
        {
            var discussions = JObject.Parse(json)["data"]?["repository"]?["discussions"];
            if (discussions?["nodes"] is JArray nodes)
            {
                foreach (var node in nodes)
                {
                    try
                    {
                        var body = (string?)node["body"] ?? "";
                        scripts.Add(new OnlineScript(body) { Url = (string?)node["url"] });
                    }
                    catch { }
                }
            }
            var pageInfo = discussions?["pageInfo"];
            endCursor = (string?)pageInfo?["endCursor"];
            hasNextPage = (bool?)pageInfo?["hasNextPage"] ?? false;
        }
        catch { }
        return new OnlineScriptPage(scripts, endCursor, hasNextPage);
    }

    /// <summary>
    /// 循环分页拉取全部脚本。带最大页数、最大总量与游标重复三重保护，避免无限循环。
    /// </summary>
    public static async Task<List<OnlineScript>> LoadAllAsync(
        Func<string?, Task<string>> fetchPage,
        int maxPages = MaxPages,
        int maxScripts = MaxScripts)
    {
        var all = new List<OnlineScript>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? after = null;

        for (var page = 0; page < maxPages && all.Count < maxScripts; page++)
        {
            var parsed = ParsePage(await fetchPage(after));
            foreach (var script in parsed.Scripts)
            {
                if (all.Count >= maxScripts) break;
                all.Add(script);
            }
            if (!parsed.HasNextPage) break;
            if (string.IsNullOrEmpty(parsed.EndCursor)) break;
            if (!seenCursors.Add(parsed.EndCursor)) break;
            after = parsed.EndCursor;
        }
        return all;
    }
}
