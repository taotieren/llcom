using System.Net;
using System.Net.Sockets;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// MCP 协议分发、配置清洗、真实工具入口与 HTTP 端到端回归测试。
/// </summary>
public sealed class McpHttpServerTests
{
    private sealed class FakeExecutor : IMcpToolExecutor
    {
        public IReadOnlyList<McpToolInfo> ListTools() =>
        [
            new McpToolInfo(
                "echo",
                "Echo the given text",
                """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
        ];

        public McpToolResult CallTool(string name, JObject? arguments) => name switch
        {
            "echo" => new McpToolResult(arguments?["text"]?.Value<string>() ?? "(empty)"),
            "broken" => new McpToolResult("tool failed", IsError: true),
            _ => new McpToolResult($"Unknown tool: {name}", IsError: true),
        };
    }

    private static JObject Parse(string json) => JObject.Parse(json);

    private static string Dispatch(string request) => McpProtocol.Dispatch(request, new FakeExecutor());

    [Fact]
    public void Initialize_ReturnsMcpProtocolVersionAndServerInfo()
    {
        var response = Parse(Dispatch("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""));
        Assert.Equal("2.0", response["jsonrpc"]?.Value<string>());
        Assert.Equal(1, response["id"]?.Value<int>());
        var result = Assert.IsType<JObject>(response["result"]);
        Assert.Equal("2025-03-26", result["protocolVersion"]?.Value<string>());
        Assert.False(result["capabilities"]?["tools"]?["listChanged"]?.Value<bool>());
        Assert.Equal("llcom", result["serverInfo"]?["name"]?.Value<string>());
        Assert.Equal(
            typeof(McpProtocol).Assembly.GetName().Version?.ToString() ?? "0.0.0.0",
            result["serverInfo"]?["version"]?.Value<string>());
    }

    [Fact]
    public void Ping_ReturnsEmptyResult()
    {
        var response = Parse(Dispatch("""{"jsonrpc":"2.0","id":"p","method":"ping"}"""));
        Assert.Equal("p", response["id"]?.Value<string>());
        Assert.Empty(Assert.IsType<JObject>(response["result"]).Properties());
    }

    [Fact]
    public void ToolsList_ReturnsExecutorToolSchemas()
    {
        var response = Parse(Dispatch("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""));
        var tools = Assert.IsType<JArray>(response["result"]?["tools"]);
        var tool = Assert.IsType<JObject>(Assert.Single(tools));
        Assert.Equal("echo", tool["name"]?.Value<string>());
        Assert.Equal("Echo the given text", tool["description"]?.Value<string>());
        Assert.Equal("object", tool["inputSchema"]?["type"]?.Value<string>());
        Assert.NotNull(((JObject)tool["inputSchema"]!)["properties"]?["text"]);
    }

    [Fact]
    public void ToolsCall_ReturnsTextContent_AndIsErrorFlag()
    {
        var ok = Parse(Dispatch(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hello"}}}"""));
        var content = Assert.IsType<JArray>(ok["result"]?["content"]);
        var first = Assert.IsType<JObject>(Assert.Single(content));
        Assert.Equal("text", first["type"]?.Value<string>());
        Assert.Equal("hello", first["text"]?.Value<string>());
        Assert.Null(ok["result"]?["isError"]);

        var bad = Parse(Dispatch(
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"missing","arguments":{}}}"""));
        Assert.True(bad["result"]?["isError"]?.Value<bool>());
        Assert.Contains("Unknown tool", bad["result"]?["content"]?[0]?["text"]?.Value<string>());
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}""")]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/progress","params":{}}""")]
    public void Notifications_AreDetected_AndProduceNoResponseBody(string json)
    {
        Assert.True(McpProtocol.IsNotification(json));
        Assert.Equal("", Dispatch(json));
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"ping"}""")]
    [InlineData("""{"jsonrpc":"1.0","method":"notifications/initialized"}""")]
    [InlineData("""{"method":"notifications/initialized"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":null,"method":"notifications/initialized"}""")]
    [InlineData("not-json")]
    [InlineData("")]
    public void NonNotifications_AreNotMarkedAsNotifications(string json)
    {
        Assert.False(McpProtocol.IsNotification(json));
    }

    [Theory]
    [InlineData("not-json", -32700)]
    [InlineData("[]", -32600)]
    [InlineData("{}", -32600)]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"ping"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"unknown/method"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":6,"method":"tools/call"}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"arguments":{}}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"echo","arguments":[1,2]}}""", -32602)]
    public void ErrorCodes_FollowJsonRpc2Spec(string request, int expectedCode)
    {
        var response = Parse(Dispatch(request));
        Assert.Equal("2.0", response["jsonrpc"]?.Value<string>());
        Assert.NotNull(response["id"]);
        Assert.Equal(expectedCode, response["error"]?["code"]?.Value<int>());
        Assert.False(string.IsNullOrWhiteSpace(response["error"]?["message"]?.Value<string>()));
    }

    [Fact]
    public void ResourcesAndPromptsList_ReturnEmptyArrays()
    {
        var resources = Parse(Dispatch("""{"jsonrpc":"2.0","id":9,"method":"resources/list"}"""));
        Assert.Empty(Assert.IsType<JArray>(resources["result"]?["resources"]));
        var prompts = Parse(Dispatch("""{"jsonrpc":"2.0","id":10,"method":"prompts/list"}"""));
        Assert.Empty(Assert.IsType<JArray>(prompts["result"]?["prompts"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("\"str\"")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":null}}""")]
    public void Dispatch_NeverThrows(string? request)
    {
        var response = Dispatch(request!);
        Assert.False(string.IsNullOrWhiteSpace(response));
        Assert.NotNull(Parse(response)["jsonrpc"]);
    }

    [Theory]
    [InlineData(null, McpHttpServer.DefaultHost)]
    [InlineData("", McpHttpServer.DefaultHost)]
    [InlineData("   ", McpHttpServer.DefaultHost)]
    [InlineData("localhost", "localhost")]
    [InlineData(" 192.168.1.10 ", "192.168.1.10")]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("::", "::")]
    [InlineData("::1", "::1")]
    [InlineData("bad/host", McpHttpServer.DefaultHost)]
    [InlineData("host:9999", McpHttpServer.DefaultHost)]
    [InlineData("http://127.0.0.1", McpHttpServer.DefaultHost)]
    public void NormalizeHost_SanitizesValues(string? input, string expected)
    {
        Assert.Equal(expected, McpHttpServer.NormalizeHost(input));
    }

    [Theory]
    [InlineData(0, McpHttpServer.UnsetPort)]
    [InlineData(-1, McpHttpServer.UnsetPort)]
    [InlineData(65536, McpHttpServer.UnsetPort)]
    [InlineData(1, 1)]
    [InlineData(8080, 8080)]
    [InlineData(65535, 65535)]
    public void NormalizePort_SanitizesValues(int input, int expected)
    {
        Assert.Equal(expected, McpHttpServer.NormalizePort(input));
        Assert.Equal(McpHttpServer.IsValidPort(expected), McpHttpServer.IsValidPort(input));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080/mcp")]
    [InlineData("http://localhost:9000", "http://localhost:9000/mcp")]
    [InlineData("http://localhost:9000/", "http://localhost:9000/mcp")]
    [InlineData("https://example.com/custom", "https://example.com/custom")]
    [InlineData("ftp://example.com/mcp", "")]
    [InlineData("file:///tmp/x", "")]
    public void NormalizeEndpoint_SanitizesValues(string? input, string expected)
    {
        Assert.Equal(expected, McpHttpClient.NormalizeEndpoint(input));
    }

    [Fact]
    public void SettingsLoadFrom_SanitizesMcpFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-mcp-settings-{Guid.NewGuid():N}.json");
        try
        {
            new Settings
            {
                mcpEnabled = true,
                mcpHost = "bad/host",
                mcpPort = 70000,
                mcpClientUrl = "localhost:9999",
            }.SaveTo(path);

            var loaded = Settings.LoadFrom(path, out var error);
            Assert.Null(error);
            Assert.True(loaded.mcpEnabled);
            Assert.Equal(McpHttpServer.DefaultHost, loaded.mcpHost);
            Assert.Equal(McpHttpServer.UnsetPort, loaded.mcpPort);
            Assert.Equal("http://localhost:9999/mcp", loaded.mcpClientUrl);
        }
        finally
        {
            foreach (var file in new[] { path, Settings.GetBackupPath(path) })
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
        }
    }

    [Fact]
    public void Settings_DefaultMcpPortIsUnset_AndIsValidPortBoundsAreStrict()
    {
        Assert.Equal(0, McpHttpServer.UnsetPort);
        Assert.Equal(McpHttpServer.UnsetPort, new Settings().mcpPort);
        Assert.False(McpHttpServer.IsValidPort(McpHttpServer.UnsetPort));
        Assert.False(McpHttpServer.IsValidPort(-1));
        Assert.False(McpHttpServer.IsValidPort(65536));
        Assert.True(McpHttpServer.IsValidPort(1));
        Assert.True(McpHttpServer.IsValidPort(8080));
        Assert.True(McpHttpServer.IsValidPort(65535));
    }

    [Fact]
    public void StartIfEnabled_WithEnabledButUnsetPort_DoesNotListenAndReportsPortRequired()
    {
        var savedEnabled = Global.setting.mcpEnabled;
        var savedHost = Global.setting.mcpHost;
        var savedPort = Global.setting.mcpPort;
        try
        {
            Global.setting.mcpEnabled = true;
            Global.setting.mcpHost = "127.0.0.1";
            Global.setting.mcpPort = McpHttpServer.UnsetPort;
            McpHttpServer.Shared.StartIfEnabled();

            Assert.False(McpHttpServer.Shared.IsRunning);
            Assert.Equal("", McpHttpServer.Shared.Endpoint);
            Assert.Contains("端口", McpHttpServer.Shared.LastError ?? "");
            Assert.Contains("1-65535", McpHttpServer.Shared.LastError ?? "");
            Assert.Contains("port", McpHttpServer.Shared.LastError ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            McpHttpServer.Shared.Stop();
            Global.setting.mcpEnabled = savedEnabled;
            Global.setting.mcpHost = savedHost;
            Global.setting.mcpPort = savedPort;
        }
    }

    [Fact]
    public void McpTools_SharedListsNineExpectedTools()
    {
        var names = McpTools.Shared.ListTools().Select(t => t.Name).ToArray();
        Assert.Equal(
        [
            "list_serial_ports",
            "get_serial_status",
            "open_serial_port",
            "close_serial_port",
            "send_serial_data",
            "read_recent_traffic",
            "clear_traffic",
            "get_lua_logs",
            "list_scripts",
        ], names);
        foreach (var tool in McpTools.Shared.ListTools())
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            var schema = JObject.Parse(tool.InputSchemaJson);
            Assert.Equal("object", schema["type"]?.Value<string>());
            Assert.NotNull(schema["properties"]);
            Assert.NotNull(schema["required"]);
        }
    }

    [Fact]
    public void McpTools_InvalidArgumentsAndUnknownTool_ReturnIsError()
    {
        var unknown = McpTools.Shared.CallTool("no_such_tool", new JObject());
        Assert.True(unknown.IsError);

        var badKind = McpTools.Shared.CallTool("list_scripts", JObject.Parse("""{"kind":"../escape"}"""));
        Assert.True(badKind.IsError);

        var missingData = McpTools.Shared.CallTool("send_serial_data", new JObject());
        Assert.True(missingData.IsError);

        var badEncoding = McpTools.Shared.CallTool("send_serial_data", JObject.Parse("""{"data":"hi","encoding":"base64"}"""));
        Assert.True(badEncoding.IsError);

        var badLimit = McpTools.Shared.CallTool("read_recent_traffic", JObject.Parse("""{"limit":"many"}"""));
        Assert.True(badLimit.IsError);
    }

    [Theory]
    [InlineData("""{"limit":0}""", 1)]
    [InlineData("""{"limit":-5}""", 1)]
    [InlineData("""{"limit":500}""", 200)]
    public void ReadRecentTraffic_ClampsLimit(string argumentsJson, int maxExpected)
    {
        var result = McpTools.Shared.CallTool("read_recent_traffic", JObject.Parse(argumentsJson));
        Assert.False(result.IsError);
        var json = JObject.Parse(result.Text);
        Assert.InRange(json["count"]!.Value<int>(), 0, maxExpected);
        Assert.NotNull(json["entries"]);
        foreach (var entry in (JArray)json["entries"]!)
        {
            Assert.NotNull(entry["send"]);
            Assert.NotNull(entry["time"]);
            Assert.NotNull(entry["text"]);
            Assert.NotNull(entry["hex"]);
        }
    }

    [Fact]
    public void GetLuaLogs_AndClearTraffic_WorkWithoutHardware()
    {
        var logs = McpTools.Shared.CallTool("get_lua_logs", JObject.Parse("""{"limit":1000}"""));
        Assert.False(logs.IsError);
        var logsJson = JObject.Parse(logs.Text);
        Assert.InRange(logsJson["count"]!.Value<int>(), 0, 200);
        Assert.NotNull(logsJson["logs"]);

        var cleared = McpTools.Shared.CallTool("clear_traffic", null);
        Assert.False(cleared.IsError);
        Assert.True(JObject.Parse(cleared.Text)["cleared"]?.Value<bool>());
        Assert.Empty(DeviceState.Shared.Traffic);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("localhost", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("192.168.1.10", false)]
    public void IsLoopbackHost_OnlyRecognizesLocalLoopback(string host, bool expected)
    {
        Assert.Equal(expected, McpHttpServer.IsLoopbackHost(host));
    }

    [Theory]
    [InlineData("127.0.0.1", new[] { "::1", "127.0.0.1" })]
    [InlineData("localhost", new[] { "::1", "127.0.0.1" })]
    [InlineData("::1", new[] { "::1", "127.0.0.1" })]
    [InlineData("0.0.0.0", new[] { "0.0.0.0" })]
    [InlineData("::", new[] { "::" })]
    [InlineData("192.168.1.10", new[] { "192.168.1.10" })]
    public void ResolveBindAddresses_DefaultStaysLoopbackOnly_AndLoopbackGetsDualStack(string host, string[] expected)
    {
        Assert.Equal(expected.Length, McpHttpServer.ResolveBindAddresses(host).Length);
        foreach (var (address, name) in McpHttpServer.ResolveBindAddresses(host).Zip(expected))
            Assert.Equal(name, address.ToString());
    }

    [Fact]
    public void EndpointHint_ShowsCopyableIpv6LoopbackExample()
    {
        var savedEnabled = Global.setting.mcpEnabled;
        var savedHost = Global.setting.mcpHost;
        var savedPort = Global.setting.mcpPort;
        var port = FindFreeLoopbackPort();
        try
        {
            Global.setting.mcpEnabled = true;
            Global.setting.mcpHost = "127.0.0.1";
            Global.setting.mcpPort = port;
            McpHttpServer.Shared.StartIfEnabled();
            if (!McpHttpServer.Shared.IsRunning) return;

            Assert.Equal($"http://127.0.0.1:{port}/mcp", McpHttpServer.Shared.Endpoint);
            Assert.Equal($"http://[::1]:{port}/mcp", McpHttpServer.Shared.Ipv6LoopbackEndpoint);
            Assert.Equal(
                $"http://127.0.0.1:{port}/mcp (IPv6: http://[::1]:{port}/mcp)",
                McpHttpServer.Shared.EndpointHint);
            Assert.Contains(DeviceState.Shared.Entries, e => e.Contains($"http://[::1]:{port}/mcp", StringComparison.Ordinal));
        }
        finally
        {
            McpHttpServer.Shared.Stop();
            Global.setting.mcpEnabled = savedEnabled;
            Global.setting.mcpHost = savedHost;
            Global.setting.mcpPort = savedPort;
        }
    }

    [Fact]
    public async Task HttpLoopback_DualStack_DefaultHostAcceptsIpv4AndIpv6AndLocalhost()
    {
        var savedEnabled = Global.setting.mcpEnabled;
        var savedHost = Global.setting.mcpHost;
        var savedPort = Global.setting.mcpPort;
        var port = FindFreeLoopbackPort();
        try
        {
            Global.setting.mcpEnabled = true;
            Global.setting.mcpHost = "127.0.0.1";
            Global.setting.mcpPort = port;
            McpHttpServer.Shared.StartIfEnabled();
            if (!McpHttpServer.Shared.IsRunning) return;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            foreach (var url in new[]
            {
                $"http://127.0.0.1:{port}/mcp",
                $"http://[::1]:{port}/mcp",
                $"http://localhost:{port}/mcp",
            })
            {
                var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json"),
                };
                try
                {
                    var response = await http.SendAsync(request);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Contains("\"id\":1", await response.Content.ReadAsStringAsync());
                }
                catch (HttpRequestException)
                {
                    // 沙箱禁用 IPv6 回环时，仅要求 IPv4 回环可达（CreateListeners 回退语义）。
                    Assert.Contains("127.0.0.1", url, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            McpHttpServer.Shared.Stop();
            Global.setting.mcpEnabled = savedEnabled;
            Global.setting.mcpHost = savedHost;
            Global.setting.mcpPort = savedPort;
        }
    }

    private static int FindFreeLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task HttpLoopback_EndToEnd_ServerAndClient()
    {
        var savedEnabled = Global.setting.mcpEnabled;
        var savedHost = Global.setting.mcpHost;
        var savedPort = Global.setting.mcpPort;
        var port = FindFreeLoopbackPort();
        try
        {
            Global.setting.mcpEnabled = true;
            Global.setting.mcpHost = "127.0.0.1";
            Global.setting.mcpPort = port;
            McpHttpServer.Shared.StartIfEnabled();
            if (!McpHttpServer.Shared.IsRunning)
            {
                // 沙箱禁止 loopback 监听时跳过端到端网络断言，只保留协议层验证。
                return;
            }

            Assert.Equal($"http://127.0.0.1:{port}/mcp", McpHttpServer.Shared.Endpoint);

            var session = await McpHttpClient.Shared.ConnectAsync(McpHttpServer.Shared.Endpoint);
            Assert.Equal("2025-03-26", session.ProtocolVersion);
            Assert.Contains("llcom", session.ServerInfoJson);

            var tools = await McpHttpClient.Shared.ListToolsAsync(session);
            Assert.Equal(9, tools.Count);
            Assert.Contains(tools, t => t.Name == "list_scripts");

            var text = await McpHttpClient.Shared.CallToolAsync(
                session, "list_scripts", """{"kind":"user_script_run"}""");
            var json = JObject.Parse(text);
            Assert.Equal("user_script_run", json["kind"]?.Value<string>());
            Assert.Contains("default", ((JArray)json["scripts"]!).Select(s => s.Value<string>()));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                McpHttpClient.Shared.CallToolAsync(session, "list_scripts", """{"kind":"invalid_kind"}"""));

            // 通知返回 202 且无响应体；GET/未知路径分别返回 405/404。
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var notification = await http.PostAsync(
                McpHttpServer.Shared.Endpoint,
                new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Accepted, notification.StatusCode);
            Assert.Empty(await notification.Content.ReadAsStringAsync());

            var get = await http.GetAsync(McpHttpServer.Shared.Endpoint);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
            var missing = await http.GetAsync($"http://127.0.0.1:{port}/other");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            // text/event-stream 响应模式。
            using var sseRequest = new HttpRequestMessage(HttpMethod.Post, McpHttpServer.Shared.Endpoint);
            sseRequest.Headers.Accept.ParseAdd("text/event-stream");
            sseRequest.Content = new StringContent(
                """{"jsonrpc":"2.0","id":99,"method":"ping"}""", Encoding.UTF8, "application/json");
            var sse = await http.SendAsync(sseRequest);
            Assert.Equal(HttpStatusCode.OK, sse.StatusCode);
            Assert.Contains("text/event-stream", sse.Content.Headers.ContentType?.MediaType ?? "");
            var sseBody = await sse.Content.ReadAsStringAsync();
            Assert.StartsWith("event: message\ndata: ", sseBody);
            Assert.Contains("\"id\":99", sseBody);
        }
        catch (SocketException)
        {
            // 沙箱禁止监听时跳过端到端测试。
        }
        finally
        {
            McpHttpServer.Shared.Stop();
            Global.setting.mcpEnabled = savedEnabled;
            Global.setting.mcpHost = savedHost;
            Global.setting.mcpPort = savedPort;
        }
    }
}
