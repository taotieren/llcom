using System.Globalization;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;
using NLua;
using Xunit;
using ArcLuaEnv = Llcom.Arc.LuaEnv.LuaEnv;

namespace Llcom.Arc.Tests;

/// <summary>
/// Lua 复合通道二进制载荷回归：NLua 按 State.Encoding(UTF8) 解码 Lua 字符串会破坏
/// 0x00/0x80-0xFF 等原始字节；apiSend 的 table 字段需经 LuaApis.ToBytes 原样转成 byte[]，
/// 同时保持普通字符串路径的既有编码语义与旧版 lua 全局/异常事件语义。
/// </summary>
public sealed class LuaBinaryPayloadTests
{
    private static readonly byte[] Binary =
        { 0x00, 0x41, 0x7F, 0x80, 0xFE, 0xFF, 0x00, 0x42, 0xC3, 0x28 };

    private static string LuaBinaryLiteral(byte[] bytes) =>
        "string.char(" + string.Join(",", bytes.Select(b => b.ToString(CultureInfo.InvariantCulture))) + ")";

    [Fact]
    public void Send_TablePayload_KeepsRawBytesThroughLuaApisToBytes()
    {
        var channel = "test.mqtt.binary." + Guid.NewGuid().ToString("N");
        byte[]? captured = null;
        string? topic = null;
        object? qos = null;
        string? payloadTypeInCallback = null;

        LuaApis.SendChannelsRegister(channel, (data, table) =>
        {
            Assert.Null(data);
            Assert.NotNull(table);
            payloadTypeInCallback = table!["payload"]?.GetType().Name;
            topic = table["topic"] as string;
            qos = table["qos"];
            captured = LuaApis.ToBytes(table["payload"]);
            return true;
        });

        using var lua = new Lua();
        lua.State.Encoding = Encoding.UTF8;
        lua.DoString($"t = {{ topic = '中文主题', payload = {LuaBinaryLiteral(Binary)}, qos = 0 }}");
        var table = lua.GetTable("t");

        Assert.True(LuaApis.Send(channel, null, table));
        Assert.Equal(Binary, captured);
        Assert.Equal("中文主题", topic);
        Assert.Equal(0, Convert.ToInt32(qos, CultureInfo.InvariantCulture));
        Assert.Equal("Byte[]", payloadTypeInCallback);
        // 回调结束后原始 Lua 字符串应被还原，state 编码不变。
        Assert.Equal("String", table["payload"]?.GetType().Name);
        Assert.Equal(Encoding.UTF8, lua.State.Encoding);
    }

    [Fact]
    public void LuaLoader_ApiSend_ScriptPath_PreservesCompositeChannelBinary()
    {
        var mqtt = "test.mqtt.script." + Guid.NewGuid().ToString("N");
        var netlab = "test.netlab.script." + Guid.NewGuid().ToString("N");
        var udp = "test.udp.script." + Guid.NewGuid().ToString("N");
        byte[]? mqttPayload = null;
        string? mqttTopic = null;
        byte[]? netlabData = null;
        string? netlabClient = null;
        byte[]? udpData = null;
        string? udpFrom = null;

        LuaApis.SendChannelsRegister(mqtt, (_, t) =>
        {
            mqttTopic = t?["topic"] as string;
            mqttPayload = LuaApis.ToBytes(t?["payload"]);
            return true;
        });
        LuaApis.SendChannelsRegister(netlab, (_, t) =>
        {
            netlabClient = t?["client"] as string;
            netlabData = LuaApis.ToBytes(t?["data"]);
            return true;
        });
        LuaApis.SendChannelsRegister(udp, (_, t) =>
        {
            udpFrom = t?["from"] as string;
            udpData = LuaApis.ToBytes(t?["data"]);
            return true;
        });

        using var lua = new Lua();
        LuaLoader.Initial(lua);
        lua.DoString($@"
local bin = {LuaBinaryLiteral(Binary)}
apiSend('{mqtt}', nil, {{ topic = '中文主题', payload = bin, qos = 0 }})
apiSend('{netlab}', nil, {{ client = 'session-1', data = bin }})
apiSend('{udp}', nil, {{ from = '127.0.0.1:8080', data = bin }})
");
        Assert.Equal(Binary, mqttPayload);
        Assert.Equal("中文主题", mqttTopic);
        Assert.Equal(Binary, netlabData);
        Assert.Equal("session-1", netlabClient);
        Assert.Equal(Binary, udpData);
        Assert.Equal("127.0.0.1:8080", udpFrom);
        Assert.Equal(Encoding.UTF8, lua.State.Encoding);
    }

    [Fact]
    public void LuaApis_ToBytes_And_UartTextPath_KeepEncodingSemantics()
    {
        var encoding = Global.setting.encoding;
        var channel = "test.uart.text." + Guid.NewGuid().ToString("N");
        byte[]? sent = null;
        LuaApis.SendChannelsRegister(channel, (data, table) =>
        {
            Assert.Null(table);
            sent = data;
            return true;
        });

        try
        {
            Global.setting.encoding = 65001;
            Assert.Equal(Global.GetEncoding().GetBytes("AB中"), LuaApis.ToBytes("AB中"));

            using var lua = new Lua();
            LuaLoader.Initial(lua);
            lua.DoString($"apiSend('{channel}', '中文文本')");
            Assert.Equal(Global.GetEncoding().GetBytes("中文文本"), sent);
        }
        finally
        {
            Global.setting.encoding = encoding;
        }
    }

    [Fact]
    public void LuaEnv_InputAndLuaAliases_AndErrorEventMatchLegacySemantics()
    {
        var input = new { marker = "lua-alias-marker" };
        using var env = new ArcLuaEnv(input);
        Assert.Same(input, env.lua["input"]);
        Assert.Same(input, env.lua["lua"]);
        Assert.Same(env, env.lua["@this"]);
        Assert.Equal("lua-alias-marker", env.DoString("return input.marker")[0]?.ToString());
        Assert.Equal("lua-alias-marker", env.DoString("return lua.marker")[0]?.ToString());

        var errors = new List<string>();
        env.ErrorEvent += (_, msg) => errors.Add(msg);
        Assert.ThrowsAny<Exception>(() => env.DoString("error('lua-binary-test-error')"));
        Assert.Contains(errors, msg => msg.Contains("lua-binary-test-error", StringComparison.Ordinal));

        var badFile = Path.Combine(Path.GetTempPath(), $"llcom-lua-err-{Guid.NewGuid():N}.lua");
        File.WriteAllText(badFile, "error('lua-file-test-error')", Encoding.UTF8);
        try
        {
            Assert.ThrowsAny<Exception>(() => env.DoFile(badFile));
        }
        finally
        {
            if (File.Exists(badFile)) File.Delete(badFile);
        }
        Assert.Contains(errors, msg => msg.Contains("lua-file-test-error", StringComparison.Ordinal));
    }
}
