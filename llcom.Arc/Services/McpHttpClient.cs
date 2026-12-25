using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Llcom.Arc.Services;

/// <summary>
/// MCP Streamable HTTP 客户端。POST JSON-RPC 2.0，兼容 application/json 与 text/event-stream 响应，
/// 并保存/回传服务端下发的 Mcp-Session-Id。
/// </summary>
public sealed class McpHttpClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly ConcurrentDictionary<string, string> SessionIds = new(StringComparer.OrdinalIgnoreCase);

    public static McpHttpClient Shared { get; } = new();

    private McpHttpClient() { }

    public sealed record McpClientSession(
        string Endpoint,
        string? SessionId,
        string ProtocolVersion,
        string ServerInfoJson);

    /// <summary>清洗 MCP 服务端地址：空返回 ""；补齐 http://；无路径或仅 "/" 时补 /mcp；仅允许 http/https。</summary>
    public static string NormalizeEndpoint(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var text = url.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return "";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return "";
        if (string.IsNullOrEmpty(uri.Host)) return "";
        var path = string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/"
            ? "/mcp"
            : uri.AbsolutePath;
        return $"{uri.Scheme}://{uri.Authority}{path}";
    }

    /// <summary>连接并初始化 MCP 会话：先 initialize，再发送 notifications/initialized。</summary>
    public Task<McpClientSession> ConnectAsync(string url, CancellationToken cancellationToken = default)
        => ConnectCoreAsync(url, cancellationToken);

    private static async Task<McpClientSession> ConnectCoreAsync(string url, CancellationToken cancellationToken)
    {
        var endpoint = NormalizeEndpoint(url);
        if (string.IsNullOrEmpty(endpoint))
            throw new ArgumentException("Invalid MCP endpoint URL", nameof(url));

        // 重连时清除该端点缓存的旧会话 id，避免 initialize 携带已失效的 Mcp-Session-Id。
        SessionIds.TryRemove(endpoint, out _);

        var initialize = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "initialize",
            ["params"] = new JObject
            {
                ["protocolVersion"] = McpProtocol.ProtocolVersion,
                ["capabilities"] = new JObject(),
                ["clientInfo"] = new JObject
                {
                    ["name"] = McpProtocol.ServerName,
                    ["version"] = McpProtocol.ServerVersion,
                },
            },
        };
        var (response, sessionId) = await PostAsync(
            endpoint, initialize.ToString(Formatting.None), null, cancellationToken).ConfigureAwait(false);
        var result = RequireResult(response);
        var protocolVersion = result["protocolVersion"]?.Value<string>() ?? McpProtocol.ProtocolVersion;
        var serverInfoJson = result["serverInfo"]?.ToString(Formatting.None) ?? "{}";
        var session = new McpClientSession(endpoint, sessionId, protocolVersion, serverInfoJson);

        try
        {
            await PostAsync(
                endpoint,
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                sessionId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 通知失败不影响已获得的会话信息。
        }
        return session;
    }

    /// <summary>获取服务端声明的工具列表。</summary>
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(
        McpClientSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/list",
        };
        var (response, _) = await PostAsync(
            session.Endpoint, request.ToString(Formatting.None), session.SessionId, cancellationToken)
            .ConfigureAwait(false);
        var result = RequireResult(response);
        var tools = new List<McpToolInfo>();
        if (result["tools"] is not JArray array) return tools;
        foreach (var item in array)
        {
            if (item is not JObject tool) continue;
            var name = tool["name"]?.Value<string>();
            if (string.IsNullOrEmpty(name)) continue;
            tools.Add(new McpToolInfo(
                name,
                tool["description"]?.Value<string>() ?? "",
                tool["inputSchema"]?.ToString(Formatting.None) ?? "{}"));
        }
        return tools;
    }

    /// <summary>调用远端工具，返回 content 中所有 text 拼接结果；isError=true 时抛出 InvalidOperationException。</summary>
    public async Task<string> CallToolAsync(
        McpClientSession session, string name, string? argumentsJson, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tool name is required", nameof(name));

        var parameters = new JObject { ["name"] = name };
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            JToken parsed;
            try { parsed = JToken.Parse(argumentsJson); }
            catch (JsonException ex) { throw new ArgumentException($"Invalid argumentsJson: {ex.Message}", nameof(argumentsJson), ex); }
            if (parsed is not JObject args)
                throw new ArgumentException("argumentsJson must be a JSON object", nameof(argumentsJson));
            parameters["arguments"] = args;
        }

        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 3,
            ["method"] = "tools/call",
            ["params"] = parameters,
        };
        var (response, _) = await PostAsync(
            session.Endpoint, request.ToString(Formatting.None), session.SessionId, cancellationToken)
            .ConfigureAwait(false);
        var result = RequireResult(response);

        var texts = new List<string>();
        if (result["content"] is JArray content)
        {
            foreach (var item in content)
            {
                var text = (item as JObject)?["text"]?.Value<string>();
                if (!string.IsNullOrEmpty(text)) texts.Add(text);
            }
        }
        var joined = string.Join("\n", texts);
        if (result["isError"]?.Value<bool>() == true)
            throw new InvalidOperationException(string.IsNullOrEmpty(joined) ? "MCP tool call failed" : joined);
        return joined;
    }

    private static async Task<(JObject Response, string? SessionId)> PostAsync(
        string endpoint, string json, string? sessionId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var effectiveSessionId = SessionIds.TryGetValue(endpoint, out var stored) && !string.IsNullOrEmpty(stored)
            ? stored
            : sessionId;
        if (!string.IsNullOrEmpty(effectiveSessionId))
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", effectiveSessionId);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var newSessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var values)
            ? values.FirstOrDefault()
            : null;
        if (!string.IsNullOrEmpty(newSessionId))
            SessionIds[endpoint] = newSessionId!;

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"MCP HTTP {(int)response.StatusCode}: {body}");

        var parsed = ParseResponse(body, response.Content.Headers.ContentType?.MediaType ?? "");
        return (parsed, newSessionId);
    }

    private static JObject ParseResponse(string body, string mediaType)
    {
        if (string.IsNullOrWhiteSpace(body)) return new JObject();
        if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            string? lastData = null;
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line["data:".Length..];
                if (data.StartsWith(' ')) data = data[1..];
                if (!string.IsNullOrWhiteSpace(data)) lastData = data;
            }
            if (lastData is null)
                throw new InvalidOperationException("MCP SSE response contained no data line");
            body = lastData;
        }
        try
        {
            return JObject.Parse(body);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Invalid MCP JSON response: {ex.Message}", ex);
        }
    }

    private static JObject RequireResult(JObject response)
    {
        if (response["error"] is JObject error)
            throw new InvalidOperationException(
                $"MCP error {(error["code"]?.Value<int>() ?? 0)}: {error["message"]?.Value<string>() ?? "Unknown error"}");
        return response["result"] as JObject
            ?? throw new InvalidOperationException("MCP response missing result object");
    }
}
