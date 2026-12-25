using System.Reflection;
using Newtonsoft.Json.Linq;

namespace Llcom.Arc.Services;

/// <summary>MCP tools/list 中的单个工具描述。</summary>
public sealed record McpToolInfo(string Name, string Description, string InputSchemaJson);

/// <summary>MCP tools/call 的工具执行结果。</summary>
public sealed record McpToolResult(string Text, bool IsError = false);

/// <summary>MCP 工具执行器。由真实业务服务实现，协议层不关心具体工具。</summary>
public interface IMcpToolExecutor
{
    IReadOnlyList<McpToolInfo> ListTools();
    McpToolResult CallTool(string name, JObject? arguments);
}

/// <summary>
/// MCP Streamable HTTP（JSON 响应模式）的 JSON-RPC 2.0 协议分发。
/// <see cref="Dispatch"/> 为纯函数：任何输入都不抛异常，始终返回可序列化的 JSON-RPC 响应字符串
///（通知返回空字符串，由传输层回复 202 Accepted）。
/// </summary>
public static class McpProtocol
{
    public const string ProtocolVersion = "2025-03-26";
    public const string ServerName = "llcom";

    /// <summary>
    /// 与 AboutPage 显示的版本同源：取执行程序集的 AssemblyVersion（由 csproj &lt;Version&gt; 生成），
    /// 避免版本升级后 MCP initialize 返回过期版本号。
    /// </summary>
    public static string ServerVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";

    private const int ParseError = -32700;
    private const int InvalidRequest = -32600;
    private const int MethodNotFound = -32601;
    private const int InvalidParams = -32602;
    private const int InternalError = -32603;

    /// <summary>
    /// 判断是否是 JSON-RPC 2.0 通知：jsonrpc == "2.0"、method 为非空字符串、且不含 "id" 成员。
    /// </summary>
    public static bool IsNotification(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var token = JToken.Parse(json);
            if (token is not JObject request) return false;
            if (!string.Equals(ValueOf(request, "jsonrpc"), "2.0", StringComparison.Ordinal)) return false;
            if (request.ContainsKey("id")) return false;
            return !string.IsNullOrWhiteSpace(ValueOf(request, "method"));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 分发一条 JSON-RPC 2.0 请求；返回响应 JSON 字符串。通知返回 ""（传输层应回复 202 无响应体）。
    /// </summary>
    public static string Dispatch(string json, IMcpToolExecutor executor)
    {
        JObject? request;
        try
        {
            var token = JToken.Parse(json ?? "");
            request = token as JObject;
            if (request is null) return ErrorResponse(JValue.CreateNull(), InvalidRequest, "Invalid Request");
        }
        catch
        {
            return ErrorResponse(JValue.CreateNull(), ParseError, "Parse error");
        }

        var id = request["id"]?.DeepClone() ?? JValue.CreateNull();
        try
        {
            if (!string.Equals(ValueOf(request, "jsonrpc"), "2.0", StringComparison.Ordinal))
                return ErrorResponse(id, InvalidRequest, "Invalid Request");

            var method = ValueOf(request, "method");
            if (string.IsNullOrWhiteSpace(method))
                return ErrorResponse(id, InvalidRequest, "Invalid Request");

            // 通知无 id，服务端不返回响应体（由传输层转为 202 Accepted）。
            if (!request.ContainsKey("id")) return "";

            if (executor is null)
                return ErrorResponse(id, InternalError, "Internal error");

            var result = method switch
            {
                "initialize" => BuildInitializeResult(),
                "ping" => new JObject(),
                "resources/list" => new JObject { ["resources"] = new JArray() },
                "prompts/list" => new JObject { ["prompts"] = new JArray() },
                "tools/list" => BuildToolsListResult(executor),
                "tools/call" => BuildToolCallResult(request, executor),
                _ => null,
            };

            return result is null
                ? ErrorResponse(id, MethodNotFound, "Method not found")
                : SuccessResponse(id, result);
        }
        catch (JsonRpcException ex)
        {
            return ErrorResponse(id, ex.Code, ex.Message);
        }
        catch
        {
            return ErrorResponse(id, InternalError, "Internal error");
        }
    }

    private static JObject BuildInitializeResult() => new()
    {
        ["protocolVersion"] = ProtocolVersion,
        ["capabilities"] = new JObject
        {
            ["tools"] = new JObject { ["listChanged"] = false },
        },
        ["serverInfo"] = new JObject
        {
            ["name"] = ServerName,
            ["version"] = ServerVersion,
        },
    };

    private static JObject BuildToolsListResult(IMcpToolExecutor executor)
    {
        var tools = new JArray();
        foreach (var tool in executor.ListTools())
        {
            if (tool is null || string.IsNullOrWhiteSpace(tool.Name)) continue;
            JToken schema;
            try
            {
                schema = JToken.Parse(string.IsNullOrWhiteSpace(tool.InputSchemaJson) ? "{}" : tool.InputSchemaJson);
            }
            catch
            {
                throw new JsonRpcException(InternalError, "Internal error");
            }
            tools.Add(new JObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description ?? "",
                ["inputSchema"] = schema,
            });
        }
        return new JObject { ["tools"] = tools };
    }

    private static JObject BuildToolCallResult(JObject request, IMcpToolExecutor executor)
    {
        if (request["params"] is not JObject parameters)
            throw new JsonRpcException(InvalidParams, "Invalid params: missing params object");

        var name = ValueOf(parameters, "name");
        if (string.IsNullOrWhiteSpace(name))
            throw new JsonRpcException(InvalidParams, "Invalid params: missing tool name");

        JObject? arguments = null;
        if (parameters.TryGetValue("arguments", out var argumentsToken) && argumentsToken.Type != JTokenType.Null)
        {
            if (argumentsToken is not JObject argsObject)
                throw new JsonRpcException(InvalidParams, "Invalid params: arguments must be an object");
            arguments = argsObject;
        }

        McpToolResult result;
        try
        {
            result = executor.CallTool(name, arguments);
        }
        catch (Exception ex)
        {
            throw new JsonRpcException(InternalError, $"Internal error: {ex.Message}");
        }

        var content = new JArray
        {
            new JObject
            {
                ["type"] = "text",
                ["text"] = result?.Text ?? "",
            },
        };
        var toolResult = new JObject { ["content"] = content };
        if (result is { IsError: true })
            toolResult["isError"] = true;
        return toolResult;
    }

    private static string SuccessResponse(JToken id, JObject result) => new JObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result,
    }.ToString(Newtonsoft.Json.Formatting.None);

    private static string ErrorResponse(JToken id, int code, string message) => new JObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    }.ToString(Newtonsoft.Json.Formatting.None);

    private static string? ValueOf(JObject obj, string key) =>
        obj.TryGetValue(key, out var token) && token.Type == JTokenType.String ? token.Value<string>() : null;

    private sealed class JsonRpcException : Exception
    {
        public int Code { get; }
        public JsonRpcException(int code, string message) : base(message) => Code = code;
    }
}
