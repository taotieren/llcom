using Llcom.Arc;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

public class CoreTests
{
    [Fact]
    public void HexCodec_ParsesSpaceSeparatedBytes()
    {
        var bytes = HexCodec.Parse("01 0A FF");
        Assert.Equal(new byte[] { 0x01, 0x0A, 0xFF }, bytes);
    }

    [Fact]
    public void HexCodec_ParsesContinuousBytes()
    {
        var bytes = HexCodec.Parse("010AFF");
        Assert.Equal(new byte[] { 0x01, 0x0A, 0xFF }, bytes);
    }

    [Fact]
    public void HexCodec_RejectsOddLength()
    {
        Assert.Throws<FormatException>(() => HexCodec.Parse("010"));
    }

    [Fact]
    public void HexCodec_ToHexUsesUppercaseWithSpaces()
    {
        Assert.Equal("01 0A FF", HexCodec.ToHex(new byte[] { 0x01, 0x0A, 0xFF }));
    }

    [Fact]
    public void PlatformInfo_CurrentIsNotEmpty()
    {
        Assert.False(string.IsNullOrWhiteSpace(PlatformInfo.Current));
        Assert.False(string.IsNullOrWhiteSpace(PlatformInfo.Architecture));
    }

    [Fact]
    public void LuaRuntime_CanEvaluateExpression()
    {
        var result = LuaRuntimeCheck.Describe();
        Assert.StartsWith("Lua runtime: ok (42)", result);
    }

    [Fact]
    public void MqttChannel_InitializesAsStopped()
    {
        using var channel = MqttChannel.Create();
        Assert.False(channel.IsConnected);
        Assert.Equal("Stopped", channel.Status);
    }

    [Fact]
    public void UsbChannel_InitializesAsStopped()
    {
        using var channel = UsbChannel.Create();
        Assert.False(channel.IsConnected);
        Assert.Equal("Stopped", channel.Status);
    }

    [Fact]
    public void LogReader_FiltersAndReturnsTail()
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-log-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, new[] { "alpha", "needle one", "beta", "needle two" });
        try
        {
            var result = LogReader.ReadTail(path, 10, "needle");
            Assert.Equal(new[] { "needle one", "needle two" }, result);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LogReader_ReturnsNoMatchesMessage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-log-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "alpha");
        try
        {
            var result = LogReader.ReadTail(path, 10, "missing");
            Assert.Equal(new[] { "(no matches)" }, result);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LanguageService_LoadsCurrentLanguageFiles()
    {
        var service = Llcom.Arc.Services.LanguageService.Instance;
        service.Load("en-US");
        Assert.Equal("Settings", service.T("ArcSettings", "fallback"));
        Assert.Equal("fallback", service.T("MissingKey", "fallback"));

        service.Load("zh-CN");
        Assert.Equal("设置", service.T("ArcSettings", "fallback"));
        service.Load("en-US");
    }

    [Fact]
    public void Settings_QuickSendListNamesMatchCurrentProject()
    {
        var settings = new Llcom.Arc.Models.Settings();
        Assert.Equal("未命名0", settings.GetQuickListName(0));
        Assert.Equal("未命名9", settings.GetQuickListName(9));
    }

    [Fact]
    public void OnlineScript_ParsesCurrentMarkdownFormat()
    {
        const string body = """
            - author
            - name
            - description
            - 7
            - note

            ```lua
            print('ok')
            ```
            """;

        var script = new Llcom.Arc.Models.OnlineScript(body);
        Assert.Equal("author", script.Author);
        Assert.Equal("name", script.Name);
        Assert.Equal("description", script.Description);
        Assert.Equal(7, script.Version);
        Assert.Equal("note", script.Note);
        Assert.Equal("print('ok')", script.Script);
    }

    [Fact]
    public void Settings_SaveAndLoadFromExplicitPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-settings-{Guid.NewGuid():N}.json");
        var settings = new Llcom.Arc.Models.Settings
        {
            baudRate = 921600,
            dataBits = 7,
            hexSend = true,
            mqttServer = "test.local",
        };

        try
        {
            settings.SaveTo(path);
            var loaded = Llcom.Arc.Models.Settings.LoadFrom(path);
            Assert.Equal(921600, loaded.baudRate);
            Assert.Equal(7, loaded.dataBits);
            Assert.True(loaded.hexSend);
            Assert.Equal("test.local", loaded.mqttServer);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Settings_LoadFromMissingFileReturnsDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-settings-{Guid.NewGuid():N}.json");
        var loaded = Llcom.Arc.Models.Settings.LoadFrom(path);
        Assert.Equal(115200, loaded.baudRate);
        Assert.Equal(8, loaded.dataBits);
    }

    [Fact]
    public void Logger_ShowDataRaisesDataShowTask()
    {
        Llcom.Arc.Tools.DataShow? seen = null;
        EventHandler<Llcom.Arc.Tools.DataShow> handler = (_, item) => seen = item;
        Llcom.Arc.Tools.Logger.DataShowTask += handler;
        try
        {
            Llcom.Arc.Tools.Logger.ShowData(new byte[] { 1, 2, 3 }, true);
            Assert.NotNull(seen);
            Assert.Equal(new byte[] { 1, 2, 3 }, seen!.data);
            Assert.IsType<Llcom.Arc.Tools.DataShowPara>(seen);
        }
        finally
        {
            Llcom.Arc.Tools.Logger.DataShowTask -= handler;
        }
    }

    [Fact]
    public void LuaApis_LinePlotAddRaisesEvent()
    {
        Llcom.Arc.Models.LinePlotPoint? seen = null;
        EventHandler<Llcom.Arc.Models.LinePlotPoint> handler = (_, point) => seen = point;
        Llcom.Arc.LuaEnv.LuaApis.LinePlotAdd += handler;
        try
        {
            Llcom.Arc.LuaEnv.LuaApis.AddPoint(12.5, 2);
            Assert.NotNull(seen);
            Assert.Equal(12.5, seen!.N);
            Assert.Equal(2, seen.Line);
        }
        finally
        {
            Llcom.Arc.LuaEnv.LuaApis.LinePlotAdd -= handler;
        }
    }

    [Fact]
    public void QuickSendStore_RoundTripsJson()
    {
        var items = new List<Llcom.Arc.Models.ToSendData>
        {
            new() { commit = "A", text = "aa 01", hex = true },
            new() { commit = "B", text = "hello", hex = false },
        };

        var json = Llcom.Arc.Services.QuickSendStore.ExportJson(items);
        var loaded = Llcom.Arc.Services.QuickSendStore.ImportJson(json);

        Assert.Equal(2, loaded.Count);
        Assert.Equal(1, loaded[0].id);
        Assert.Equal("A", loaded[0].commit);
        Assert.True(loaded[0].hex);
        Assert.Equal("hello", loaded[1].text);
    }

    [Fact]
    public void ConversionService_AppliesHexAndBase64()
    {
        var encoding = System.Text.Encoding.UTF8;
        Assert.Equal("41 42", Llcom.Arc.Services.ConversionService.Apply("String to Hex(with space)", "AB", encoding));
        Assert.Equal("QUJD", Llcom.Arc.Services.ConversionService.Apply("String to Base64", "ABC", encoding));
        Assert.Equal("ABC", Llcom.Arc.Services.ConversionService.Apply("Base64 to String", "QUJD", encoding));
    }

    [Fact]
    public void SendActionService_RaisesSendRequested()
    {
        var raised = false;
        Action handler = () => raised = true;
        Llcom.Arc.Services.SendActionService.SendRequested += handler;
        try
        {
            Llcom.Arc.Services.SendActionService.RequestSend();
            Assert.True(raised);
        }
        finally
        {
            Llcom.Arc.Services.SendActionService.SendRequested -= handler;
        }
    }

    [Fact]
    public void TrafficTextBuilder_BuildsPacketAndContinuousModes()
    {
        var entries = new[]
        {
            new Llcom.Arc.Models.TrafficEntry(DateTime.Now, true, "TX", "", "41 0D", new byte[] { 0x41, 0x0D }),
            new Llcom.Arc.Models.TrafficEntry(DateTime.Now, false, "RX", "", "42", new byte[] { 0x42 }),
        };

        var packet = Llcom.Arc.Services.TrafficTextBuilder.Build(entries, 0, true, false, "empty");
        Assert.Contains("TX <- A␍\r", packet);
        Assert.Contains("HEX: 41 0D", packet);

        var continuous = Llcom.Arc.Services.TrafficTextBuilder.Build(entries, 0, true, true, "empty");
        Assert.Equal("BA␍\r", continuous);

        var continuousHex = Llcom.Arc.Services.TrafficTextBuilder.Build(entries, 2, true, true, "empty");
        Assert.Equal("42410D", continuousHex);
    }

    [Fact]
    public void TrafficFormatter_RespectsShowSymbols()
    {
        var data = new byte[] { (byte)'A', 0x0D, 0x0A };
        Assert.Equal("A␍␊\r\n", Llcom.Arc.Services.TrafficFormatter.Format(data, true));
        Assert.Equal("A\r\n", Llcom.Arc.Services.TrafficFormatter.Format(data, false));
    }

    [Fact]
    public void DeviceState_CapturesStructuredTraffic()
    {
        var state = Llcom.Arc.Services.DeviceState.Shared;
        state.Clear();
        Llcom.Arc.Tools.Logger.ShowData(new byte[] { 0x41, 0x42 }, true);

        var entry = state.Traffic.FirstOrDefault();
        Assert.NotNull(entry);
        Assert.True(entry!.Send);
        Assert.Equal("TX", entry.Title);
        Assert.Equal("41 42", entry.Hex);
        Assert.Equal("AB", entry.Text);
    }

    [Fact]
    public void ScriptTestService_ReturnsConvertedBytes()
    {
        var name = $"test-{Guid.NewGuid():N}";
        const string kind = "user_script_send_convert";
        try
        {
            Llcom.Arc.Services.ScriptFileStore.Write(kind, name, "return { 0xAA, 0xBB }");
            var result = Llcom.Arc.Services.ScriptTestService.Run(kind, name, "ignored", false);
            Assert.Equal(new byte[] { 0xAA, 0xBB }, result);
        }
        finally
        {
            Llcom.Arc.LuaEnv.LuaLoader.ClearRun();
            var path = Llcom.Arc.Services.ScriptFileStore.GetPath(kind, name);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ScriptFileStore_RoundTripsScript()
    {
        var name = $"test-{Guid.NewGuid():N}";
        const string kind = "user_script_send_convert";
        try
        {
            Llcom.Arc.Services.ScriptFileStore.Write(kind, name, "-- test\r\nreturn uartData");
            var text = Llcom.Arc.Services.ScriptFileStore.Read(kind, name);
            Assert.Equal("-- test\r\nreturn uartData", text);
        }
        finally
        {
            var path = Llcom.Arc.Services.ScriptFileStore.GetPath(kind, name);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Settings_StopBitValuesMatchCurrentProject()
    {
        Assert.Equal(new[] { 1, 2, 3 }, Llcom.Arc.Models.Settings.StopBitValues);
    }

    [Fact]
    public void ScriptCatalog_AlwaysIncludesDefault()
    {
        var send = Llcom.Arc.Services.ScriptCatalog.SendScripts();
        var recv = Llcom.Arc.Services.ScriptCatalog.ReceiveScripts();

        Assert.Contains("default", send);
        Assert.Contains("default", recv);
        Assert.Equal("default", send[0]);
        Assert.Equal("default", recv[0]);
    }

    [Fact]
    public void SerialConnectionService_KeepsOpenPortWithoutApplyingName()
    {
        var selection = Llcom.Arc.Services.SerialConnectionService.ResolvePortSelection(
            true,
            "/dev/ttyUSB1",
            new[] { "/dev/ttyUSB0", "/dev/ttyUSB1" },
            "/dev/ttyUSB0",
            "/dev/ttyUSB0");

        Assert.Equal("/dev/ttyUSB1", selection.SelectedPort);
        Assert.False(selection.ApplyToUart);
    }

    [Fact]
    public void SerialConnectionService_AppliesPortWhenClosed()
    {
        var selection = Llcom.Arc.Services.SerialConnectionService.ResolvePortSelection(
            false,
            "/dev/ttyUSB1",
            new[] { "/dev/ttyUSB0", "/dev/ttyUSB1" },
            "/dev/ttyUSB1",
            "");

        Assert.Equal("/dev/ttyUSB1", selection.SelectedPort);
        Assert.True(selection.ApplyToUart);
    }

    [Fact]
    public void SerialConnectionService_SelectsAvailablePort()
    {
        var service = Llcom.Arc.Services.SerialConnectionService.Shared;
        service.RefreshPorts();

        if (service.Ports.Length == 0)
        {
            Assert.Equal("", service.SelectedPort);
            return;
        }

        Assert.Contains(service.SelectedPort, service.Ports);
        Assert.NotEqual("COM1", service.SelectedPort);
        Assert.Equal(service.SelectedPort, Llcom.Arc.Tools.Global.uart.GetName());
    }

    [Fact]
    public void ToolNavigationService_RequestsSettings()
    {
        string? requested = null;
        EventHandler<string> handler = (_, tool) => requested = tool;
        Llcom.Arc.Services.ToolNavigationService.OpenToolRequested += handler;
        try
        {
            Llcom.Arc.Services.ToolNavigationService.OpenSettings();
            Assert.Equal("Settings", requested);
        }
        finally
        {
            Llcom.Arc.Services.ToolNavigationService.OpenToolRequested -= handler;
        }
    }

    [Fact]
    public void ToSendData_UsesCurrentProjectFields()
    {
        var item = new Llcom.Arc.Models.ToSendData
        {
            id = 1,
            text = "aa 01",
            hex = true,
            commit = "button",
            recvScriptPath = "default",
            recvScriptPara = "x",
        };

        Assert.Equal(1, item.id);
        Assert.Equal("aa 01", item.text);
        Assert.True(item.hex);
        Assert.Equal("button", item.commit);
        Assert.Equal("default", item.recvScriptPath);
        Assert.Equal("x", item.recvScriptPara);
    }
}
