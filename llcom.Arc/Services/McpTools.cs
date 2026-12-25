using System.Globalization;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Llcom.Arc.Services;

/// <summary>
/// MCP 工具集。所有工具均调用 llcom.Arc 已存在的真实服务，不含模拟实现。
/// </summary>
public sealed class McpTools : IMcpToolExecutor
{
    public static McpTools Shared { get; } = new();

    private const string KindUserScriptRun = "user_script_run";
    private const string KindUserScriptSendConvert = "user_script_send_convert";
    private const string KindUserScriptRecvConvert = "user_script_recv_convert";

    private static readonly HashSet<string> AllowedScriptKinds = new(StringComparer.Ordinal)
    {
        KindUserScriptRun,
        KindUserScriptSendConvert,
        KindUserScriptRecvConvert,
    };

    private static readonly HashSet<string> AllowedEncodings = new(StringComparer.OrdinalIgnoreCase)
    {
        "utf8", "hex", "ascii", "latin1", "gbk",
    };

    private static readonly IReadOnlyList<McpToolInfo> Tools =
    [
        new McpToolInfo(
            "list_serial_ports",
            "Refresh and list available serial ports plus the currently selected port.",
            """{"type":"object","properties":{},"required":[]}"""),
        new McpToolInfo(
            "get_serial_status",
            "Get current serial port connection state and UART parameters (port, isOpen, baudRate, dataBits, parity, stopBit, status).",
            """{"type":"object","properties":{},"required":[]}"""),
        new McpToolInfo(
            "open_serial_port",
            "Optionally select a serial port and apply UART parameters, then connect (open) the serial port.",
            BuildOpenSerialPortSchema()),
        new McpToolInfo(
            "close_serial_port",
            "Close the currently open serial port and return the resulting status.",
            """{"type":"object","properties":{},"required":[]}"""),
        new McpToolInfo(
            "send_serial_data",
            "Send data over the serial port (auto-opens the port if closed, matching UI behavior). Returns sentBytes, hex and outcome.",
            """{"type":"object","properties":{"data":{"type":"string","description":"Payload to send"},"encoding":{"type":"string","enum":["utf8","hex","ascii","latin1","gbk"],"default":"utf8"},"addNewline":{"type":"boolean","description":"Append CRLF (0x0D 0x0A)","default":false}},"required":["data"]}"""),
        new McpToolInfo(
            "read_recent_traffic",
            "Read the most recent serial/network traffic entries from the shared device state.",
            """{"type":"object","properties":{"limit":{"type":"integer","description":"Number of recent entries, clamped to 1..200","minimum":1,"maximum":200,"default":20}},"required":[]}"""),
        new McpToolInfo(
            "clear_traffic",
            "Clear the traffic log and data display (does not clear plot points).",
            """{"type":"object","properties":{},"required":[]}"""),
        new McpToolInfo(
            "get_lua_logs",
            "Read recent Lua print logs from the shared device state.",
            """{"type":"object","properties":{"limit":{"type":"integer","description":"Number of recent log lines, clamped to 1..200","minimum":1,"maximum":200,"default":20}},"required":[]}"""),
        new McpToolInfo(
            "list_scripts",
            "List available Lua script names for the given script kind.",
            """{"type":"object","properties":{"kind":{"type":"string","enum":["user_script_run","user_script_send_convert","user_script_recv_convert"],"default":"user_script_run"}},"required":[]}"""),
    ];

    private McpTools() { }

    /// <summary>按平台收敛 parity/stopBit 描述与取值，Unix 不暴露 termios 不支持的 Mark/Space 与 1.5 停止位。</summary>
    private static string BuildOpenSerialPortSchema()
    {
        var parity = Uart.SupportsMarkSpaceParity
            ? "0=None, 1=Odd, 2=Even, 3=Mark, 4=Space"
            : "0=None, 1=Odd, 2=Even (Mark/Space unsupported on Unix termios)";
        var parityMax = Uart.SupportsMarkSpaceParity ? 4 : 2;
        var stopBits = Uart.SupportsOnePointFiveStopBits
            ? "1=One, 2=Two, 3=OnePointFive"
            : "1=One, 2=Two (OnePointFive unsupported on Unix termios)";
        var stopBitEnum = Uart.SupportsOnePointFiveStopBits ? "[1,2,3]" : "[1,2]";
        return $$$"""{"type":"object","properties":{"port":{"type":"string","description":"Serial port name, e.g. COM3 or /dev/ttyUSB0"},"baudRate":{"type":"integer","description":"Baud rate, e.g. 115200"},"parity":{"type":"integer","description":"{{{parity}}}","minimum":0,"maximum":{{{parityMax}}}},"dataBits":{"type":"integer","minimum":5,"maximum":8},"stopBit":{"type":"integer","description":"{{{stopBits}}}","enum":{{{stopBitEnum}}}}},"required":[]}""";
    }

    public IReadOnlyList<McpToolInfo> ListTools() => Tools;

    public McpToolResult CallTool(string name, JObject? arguments)
    {
        try
        {
            var args = arguments ?? new JObject();
            return name switch
            {
                "list_serial_ports" => ListSerialPorts(),
                "get_serial_status" => GetSerialStatus(),
                "open_serial_port" => OpenSerialPort(args),
                "close_serial_port" => CloseSerialPort(),
                "send_serial_data" => SendSerialData(args),
                "read_recent_traffic" => ReadRecentTraffic(args),
                "clear_traffic" => ClearTraffic(),
                "get_lua_logs" => GetLuaLogs(args),
                "list_scripts" => ListScripts(args),
                _ => Error($"Unknown tool: {name}"),
            };
        }
        catch (Exception ex)
        {
            return Error($"Tool '{name}' failed: {ex.Message}");
        }
    }

    private static McpToolResult ListSerialPorts()
    {
        var serial = SerialConnectionService.Shared;
        serial.RefreshPorts();
        return JsonResult(new JObject
        {
            ["ports"] = new JArray(serial.Ports),
            ["selectedPort"] = serial.SelectedPort,
        });
    }

    private static McpToolResult GetSerialStatus() => JsonResult(BuildStatus());

    private static JObject BuildStatus()
    {
        var serial = SerialConnectionService.Shared;
        var setting = Global.setting;
        return new JObject
        {
            ["port"] = Global.uart.GetName(),
            ["selectedPort"] = serial.SelectedPort,
            ["isOpen"] = serial.IsOpen,
            ["baudRate"] = setting.baudRate,
            ["dataBits"] = setting.dataBits,
            ["parity"] = setting.parity,
            ["stopBit"] = setting.stopBit,
            ["status"] = serial.Status,
        };
    }

    private static McpToolResult OpenSerialPort(JObject args)
    {
        var serial = SerialConnectionService.Shared;
        var messages = new List<string>();
        var failed = false;

        if (TryGetString(args, "port", out var port) && !string.IsNullOrWhiteSpace(port))
        {
            if (serial.IsOpen && !SerialPortCatalog.PortNamesEqual(serial.SelectedPort, port))
            {
                messages.Add("Close the serial port before changing it.");
                failed = true;
            }
            serial.SelectPort(port);
        }

        if (TryGetInt(args, "baudRate", out var baudRate)
            && !Global.uart.TryApplyBaudRate(baudRate, out var baudMessage))
        {
            messages.Add(baudMessage);
            failed = true;
        }

        if (TryGetInt(args, "parity", out var parity)
            && !Global.uart.TryApplySerialParam(Uart.SerialParam.Parity, parity, out var parityMessage))
        {
            messages.Add(parityMessage);
            failed = true;
        }

        if (TryGetInt(args, "dataBits", out var dataBits)
            && !Global.uart.TryApplySerialParam(Uart.SerialParam.DataBits, dataBits, out var dataBitsMessage))
        {
            messages.Add(dataBitsMessage);
            failed = true;
        }

        if (TryGetInt(args, "stopBit", out var stopBit)
            && !Global.uart.TryApplySerialParam(Uart.SerialParam.StopBits, stopBit, out var stopBitMessage))
        {
            messages.Add(stopBitMessage);
            failed = true;
        }

        serial.Connect();
        var status = BuildStatus();
        status["connected"] = serial.IsOpen;
        status["messages"] = new JArray(messages);
        if (!serial.IsOpen) failed = true;
        return new McpToolResult(status.ToString(Formatting.None), failed);
    }

    private static McpToolResult CloseSerialPort()
    {
        SerialConnectionService.Shared.Disconnect();
        return JsonResult(BuildStatus());
    }

    private static McpToolResult SendSerialData(JObject args)
    {
        if (!TryGetString(args, "data", out var data) || string.IsNullOrEmpty(data))
            return Error("send_serial_data requires a non-empty string 'data'");

        var encoding = "utf8";
        if (args.TryGetValue("encoding", out var encodingToken) && encodingToken.Type != JTokenType.Null)
        {
            if (encodingToken.Type != JTokenType.String || !AllowedEncodings.Contains(encodingToken.Value<string>()!))
                return Error("Invalid 'encoding'; expected one of utf8, hex, ascii, latin1, gbk");
            encoding = encodingToken.Value<string>()!.ToLowerInvariant();
        }

        var addNewline = false;
        if (args.TryGetValue("addNewline", out var newlineToken) && newlineToken.Type != JTokenType.Null)
        {
            if (newlineToken.Type != JTokenType.Boolean)
                return Error("Invalid 'addNewline'; expected boolean");
            addNewline = newlineToken.Value<bool>();
        }

        // 触发 Global 静态初始化以注册 CodePagesEncodingProvider（GBK 编码需要）。
        _ = Global.setting;
        byte[] bytes;
        if (string.Equals(encoding, "hex", StringComparison.OrdinalIgnoreCase))
        {
            bytes = Global.Hex2Byte(data);
        }
        else
        {
            var codec = encoding switch
            {
                "ascii" => Encoding.ASCII,
                "latin1" => Encoding.Latin1,
                "gbk" => Encoding.GetEncoding("GBK"),
                _ => Encoding.UTF8,
            };
            bytes = codec.GetBytes(data);
        }

        if (addNewline) bytes = [.. bytes, 0x0D, 0x0A];
        if (bytes.Length == 0) return Error("send_serial_data produced no bytes");

        Exception? sendError = null;
        var outcome = SerialConnectionService.Shared.SendWithAutoOpenAsync(() =>
        {
            try { Global.uart.SendData(bytes); }
            catch (Exception ex) { sendError = ex; throw; }
        }).GetAwaiter().GetResult();

        var result = new JObject
        {
            ["sentBytes"] = bytes.Length,
            ["hex"] = Global.Byte2Hex(bytes, " "),
            ["outcome"] = outcome.ToString(),
        };
        if (sendError != null) result["error"] = sendError.Message;

        var isError = sendError != null
            || outcome is PendingSendOutcome.ConnectionFailed or PendingSendOutcome.Cancelled;
        return new McpToolResult(result.ToString(Formatting.None), isError);
    }

    private static McpToolResult ReadRecentTraffic(JObject args)
    {
        if (!TryGetLimit(args, out var limit, out var limitError)) return Error(limitError!);

        var entries = new JArray();
        foreach (var item in DeviceState.Shared.Traffic.Take(limit))
        {
            entries.Add(new JObject
            {
                ["send"] = item.Send,
                ["time"] = item.Time.ToString("O", CultureInfo.InvariantCulture),
                ["text"] = item.Text,
                ["hex"] = item.Hex,
            });
        }
        return JsonResult(new JObject { ["count"] = entries.Count, ["entries"] = entries });
    }

    private static McpToolResult ClearTraffic()
    {
        Logger.ClearData();
        return JsonResult(new JObject { ["cleared"] = true });
    }

    private static McpToolResult GetLuaLogs(JObject args)
    {
        if (!TryGetLimit(args, out var limit, out var limitError)) return Error(limitError!);

        var logs = DeviceState.Shared.LuaLogs;
        var lines = new JArray();
        foreach (var line in logs.Skip(Math.Max(0, logs.Count - limit)))
            lines.Add(line);
        return JsonResult(new JObject { ["count"] = lines.Count, ["logs"] = lines });
    }

    private static McpToolResult ListScripts(JObject args)
    {
        var kind = KindUserScriptRun;
        if (args.TryGetValue("kind", out var kindToken) && kindToken.Type != JTokenType.Null)
        {
            if (kindToken.Type != JTokenType.String || !AllowedScriptKinds.Contains(kindToken.Value<string>()!))
                return Error("Invalid 'kind'; expected user_script_run, user_script_send_convert or user_script_recv_convert");
            kind = kindToken.Value<string>()!;
        }
        return JsonResult(new JObject
        {
            ["kind"] = kind,
            ["scripts"] = new JArray(ScriptCatalog.List(kind)),
        });
    }

    private static bool TryGetLimit(JObject args, out int limit, out string? error)
    {
        limit = 20;
        error = null;
        if (!args.TryGetValue("limit", out var token) || token.Type == JTokenType.Null) return true;
        if (token.Type != JTokenType.Integer)
        {
            error = "Invalid 'limit'; expected integer";
            return false;
        }
        limit = Math.Clamp(token.Value<int>(), 1, 200);
        return true;
    }

    private static bool TryGetString(JObject args, string key, out string value)
    {
        value = "";
        if (!args.TryGetValue(key, out var token) || token.Type != JTokenType.String) return false;
        value = token.Value<string>() ?? "";
        return true;
    }

    private static bool TryGetInt(JObject args, string key, out int value)
    {
        value = 0;
        if (!args.TryGetValue(key, out var token) || token.Type != JTokenType.Integer) return false;
        value = token.Value<int>();
        return true;
    }

    private static McpToolResult JsonResult(JObject json) => new(json.ToString(Formatting.None));

    private static McpToolResult Error(string message) => new(message, IsError: true);
}
