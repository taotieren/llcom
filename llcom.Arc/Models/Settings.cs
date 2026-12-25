using Newtonsoft.Json;

namespace Llcom.Arc.Models;

/// <summary>
/// 持久化配置。字段语义来自当前主项目 llcom/Model/Settings.cs。
/// </summary>
public sealed class Settings
{
    public static readonly int[] StopBitValues = { 1, 2, 3 };

    /// <summary>
    /// 配置落盘变更通知。旧 UI 通过 [AddINotifyPropertyChangedInterface] 双向同步多个入口；
    /// 新版由 Save() 统一广播，各 UI 页订阅后经 Dispatcher 安全刷新，避免快捷开关/复选框/设置页互不知晓。
    /// </summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// 计数（SentCount/ReceivedCount）轻量变更通知。与配置 Changed 分离，
    /// 高频收发时只驱动状态栏计数，不触发其他页面的配置刷新。
    /// </summary>
    public static event EventHandler? CountersChanged;

    private static readonly object SaveLock = new();
    [ThreadStatic]
    private static bool _raisingChanged;

    /// <summary>
    /// 最近一次 LoadFrom/TryLoadFrom 的配置加载错误（含备份恢复提示），供启动流程/状态栏非阻塞提示。
    /// 加载成功或目标文件不存在时清空；错误时不会覆写损坏的 settings.json，也不会覆盖可用的 .bakup。
    /// </summary>
    public static string? LastLoadError { get; private set; }

    public string dataToSend { get; set; } = "uart data";
    public string uartPort { get; set; } = "";
    public int baudRate { get; set; } = 115200;
    public bool autoReconnect { get; set; } = true;
    public bool autoSaveLog { get; set; } = true;
    public int showHexFormat { get; set; }
    public bool hexSend { get; set; }
    public bool showSend { get; set; } = true;
    public bool showSendRaw { get; set; } = true;
    public int parity { get; set; }
    public int timeout { get; set; } = 50;
    public int dataBits { get; set; } = 8;
    public int stopBit { get; set; } = 1;
    public string sendScript { get; set; } = "default";
    public string recvScript { get; set; } = "default";
    public string runScript { get; set; } = "example";
    public bool topmost { get; set; }
    public int quickSendSelect { get; set; } = -1;
    public bool bitDelay { get; set; } = true;
    public bool autoUpdate { get; set; } = true;
    public uint maxLength { get; set; } = 10240;
    public string language { get; set; } = System.Globalization.CultureInfo.CurrentCulture.Name;
    public string theme { get; set; } = "light";
    public int encoding { get; set; } = 65001;
    public bool terminal { get; set; } = true;
    public bool extraEnter { get; set; }
    public bool EnableSymbol { get; set; } = true;
    public bool DisableLog { get; set; }

    public double windowTop { get; set; }
    public double windowLeft { get; set; }
    public double windowWidth { get; set; }
    public double windowHeight { get; set; }
    public double rightPanelWidth { get; set; }

    public int SentCount { get; set; }
    public int ReceivedCount { get; set; }

    public List<List<ToSendData>> quickSendList { get; set; } = new();

    public string mqttServer { get; set; } = "broker.emqx.io";
    public int mqttPort { get; set; } = 1883;
    public string mqttClientID { get; set; } = Guid.NewGuid().ToString();
    public bool mqttTLS { get; set; }
    public bool mqttTLSCert { get; set; }
    public string mqttTLSCertCaPath { get; set; } = "";
    public string mqttTLSCertClientPath { get; set; } = "";
    public string mqttTLSCertClientPassword { get; set; } = "";
    public bool mqttWs { get; set; }
    public string mqttWsPath { get; set; } = "/mqtt";
    public string mqttUser { get; set; } = "user";
    public string mqttPassword { get; set; } = "password";
    public int mqttKeepAlive { get; set; } = 120;
    public bool mqttCleanSession { get; set; }
    public string mqttPublishTopic { get; set; } = "your/publish/topic";
    public string mqttSubscribeTopic { get; set; } = "your/subcribe/topic";
    public bool mqttHex { get; set; }

    public string tcpClientServer { get; set; } = "qq.com";
    public int tcpClientPort { get; set; } = 80;
    public int tcpClientProtocolType { get; set; }
    public bool tcpClientHex { get; set; }
    public int tcpServerPort { get; set; } = 2333;
    public bool tcpServerHex { get; set; }
    public bool tcpReconnect { get; set; }
    public int tcpReconnectInterval { get; set; } = 5;
    public int udpServerPort { get; set; } = 2333;
    public bool udpServerHex { get; set; }
    public bool luaTestHex { get; set; }
    public bool luaTestHexRev { get; set; }

    // MCP over HTTP（Streamable HTTP）
    public bool mcpEnabled { get; set; }
    public string mcpHost { get; set; } = "127.0.0.1";
    public int mcpPort { get; set; } = 0;
    public string mcpClientUrl { get; set; } = "";

    public string quickListName0 { get; set; } = "未命名0";
    public string quickListName1 { get; set; } = "未命名1";
    public string quickListName2 { get; set; } = "未命名2";
    public string quickListName3 { get; set; } = "未命名3";
    public string quickListName4 { get; set; } = "未命名4";
    public string quickListName5 { get; set; } = "未命名5";
    public string quickListName6 { get; set; } = "未命名6";
    public string quickListName7 { get; set; } = "未命名7";
    public string quickListName8 { get; set; } = "未命名8";
    public string quickListName9 { get; set; } = "未命名9";

    // quickSend 只是 quickSendList[quickSendSelect] 的运行时视图，权威数据为 quickSendList 与 quickSendSelect。
    // 旧 settings.json 中 quickSend 可能早于 quickSendSelect 出现：若参与反序列化，
    // setter 会用默认 quickSendSelect(-1→0) 误写 quickSendList[0] 并触发 Save() 覆盖尚未读完的配置。
    // 因此仅对 JSON 忽略该属性，运行时 getter/setter（含自动 Save()）行为保持不变。
    [JsonIgnore]
    public List<ToSendData> quickSend
    {
        get
        {
            EnsureQuickSendLists();
            return quickSendList[quickSendSelect];
        }
        set
        {
            EnsureQuickSendLists();
            quickSendList[quickSendSelect] = value;
            Save();
        }
    }

    public string GetQuickListName(int index) => index switch
    {
        0 => quickListName0,
        1 => quickListName1,
        2 => quickListName2,
        3 => quickListName3,
        4 => quickListName4,
        5 => quickListName5,
        6 => quickListName6,
        7 => quickListName7,
        8 => quickListName8,
        9 => quickListName9,
        _ => $"List {index}",
    };

    public void SetQuickListName(int index, string name)
    {
        if (index < 0 || index > 9) return;
        switch (index)
        {
            case 0: quickListName0 = name; break;
            case 1: quickListName1 = name; break;
            case 2: quickListName2 = name; break;
            case 3: quickListName3 = name; break;
            case 4: quickListName4 = name; break;
            case 5: quickListName5 = name; break;
            case 6: quickListName6 = name; break;
            case 7: quickListName7 = name; break;
            case 8: quickListName8 = name; break;
            case 9: quickListName9 = name; break;
        }
        Save();
    }

    public void EnsureQuickSendLists()
    {
        if (quickSendSelect < 0 || quickSendSelect >= 10)
        {
            quickSendSelect = 0;
        }
        while (quickSendList.Count < 10)
            quickSendList.Add(new List<ToSendData>());
    }

    /// <summary>
    /// 仅广播计数变更（SentCount/ReceivedCount），不广播配置 Changed、不落盘。
    /// 对齐旧 UI 计数属性变更通知直驱状态栏，避免 TX/RX 计数受 showSend 等显示开关影响，
    /// 也避免高频收发触发其他页面的配置刷新。
    /// </summary>
    public void NotifyCountersChanged() => CountersChanged?.Invoke(null, EventArgs.Empty);

    public void Save()
    {
        SaveTo(Path.Combine(Tools.Global.ProfilePath, "settings.json"));
        // 重入保护：事件处理器若再次保存配置，不再递归广播，避免保存→重建→保存死循环。
        if (_raisingChanged) return;
        _raisingChanged = true;
        try { Changed?.Invoke(null, EventArgs.Empty); }
        finally { _raisingChanged = false; }
    }

    public void SaveTo(string path)
    {
        // 线程安全锁：避免 Lua/串口/UI 多线程并发写 settings.json 造成文件损坏或 IOException。
        lock (SaveLock)
        {
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
            }
            catch
            {
                // 配置保存失败不能影响设备通信。
            }
        }
    }

    public static string GetBackupPath(string path) => path + ".bakup";

    public static Settings Load() => LoadFrom(Path.Combine(Tools.Global.ProfilePath, "settings.json"));

    /// <summary>
    /// 加载默认配置路径，并通过 out 参数暴露加载错误（不阻塞 GUI）。
    /// </summary>
    public static Settings TryLoadFrom(out string? error)
        => LoadFrom(Path.Combine(Tools.Global.ProfilePath, "settings.json"), out error);

    public static Settings LoadFrom(string path) => LoadFrom(path, out _);

    public static Settings LoadFrom(string path, out string? error)
    {
        error = null;
        lock (SaveLock)
        {
            // 首次全新配置：仅在此处（settings.json 不存在）写入旧版 6 条快捷发送示例并落盘，
            // 避免用户清空后重启又被恢复，也不影响内存中直接 new Settings() 的预期。
            if (!File.Exists(path))
            {
                LastLoadError = null;
                var fresh = new Settings();
                fresh.EnsureQuickSendLists();
                fresh.quickSendList[0] = CreateFirstRunQuickSendExamples();
                fresh.SaveTo(path);
                UpdateBackup(path);
                return fresh;
            }

            try
            {
                var loaded = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path)) ?? new Settings();
                // 对齐旧 llcom/Tools/Global.cs:170-172：启动时重置计数与“停止打印”，
                // 避免配置里残留 DisableLog=true 导致重启后静默无界面/日志。
                loaded.SentCount = 0;
                loaded.ReceivedCount = 0;
                loaded.DisableLog = false;
                loaded.sendScript = SanitizeScriptSetting(loaded.sendScript, "default");
                loaded.recvScript = SanitizeScriptSetting(loaded.recvScript, "default");
                loaded.runScript = SanitizeScriptSetting(loaded.runScript, "example");
                // 主题仅接受 light/dark，非法值回退亮色（对齐旧 WPF AdonisUI Light），保留用户合法 dark。
                loaded.theme = Services.ThemeService.Normalize(loaded.theme);
                loaded.mcpHost = Services.McpHttpServer.NormalizeHost(loaded.mcpHost);
                loaded.mcpPort = Services.McpHttpServer.NormalizePort(loaded.mcpPort);
                loaded.mcpClientUrl = Services.McpHttpClient.NormalizeEndpoint(loaded.mcpClientUrl);
                // 对齐旧 llcom/Tools/Global.cs:331-337：每次成功读取后先删旧备份再复制，
                // 保证 .bakup 始终是最近一份可用的 settings.json。
                UpdateBackup(path);
                LastLoadError = null;
                return loaded;
            }
            catch (Exception ex)
            {
                // 对齐旧 llcom/Tools/Global.cs:164-180：不静默吞掉错误、不覆写损坏文件，
                // 保留现有 .bakup 供用户恢复，并由调用方非阻塞提示。
                var backupPath = GetBackupPath(path);
                error = $"配置文件加载失败：{path}（{ex.Message}）。" +
                        $"可前往 {backupPath} 查找备份文件，并使用该文件替换 {path} 恢复配置。";
                LastLoadError = error;
                return new Settings();
            }
        }
    }

    private static void UpdateBackup(string path)
    {
        var backupPath = GetBackupPath(path);
        try
        {
            if (File.Exists(backupPath)) File.Delete(backupPath);
            File.Copy(path, backupPath);
        }
        catch
        {
            // 备份失败不影响配置读取与设备通信。
        }
    }

    /// <summary>
    /// 对齐旧 llcom/View/MainWindow.xaml.cs:313-324 首次启动的 6 条快捷发送示例。
    /// </summary>
    private static List<ToSendData> CreateFirstRunQuickSendExamples() => new()
    {
        new ToSendData { id = 1, text = "example string", commit = "右击更改此处文字", hex = false },
        new ToSendData { id = 2, text = "lua可通过接口获取此处数据", hex = false },
        new ToSendData { id = 3, text = "aa 01 02 0d 0a", commit = "Hex数据也能发", hex = true },
        new ToSendData { id = 4, text = "此处数据会被lua处理", hex = false },
        new ToSendData { id = 5, text = "右击序号可以更改这一行的位置", hex = false },
        new ToSendData { id = 6, text = "", hex = false },
    };

    /// <summary>
    /// 清洗配置中的脚本名：拒绝 .. 与绝对路径，去掉目录分隔符仅保留文件名部分，
    /// 再按脚本文件名规则校验；非法时回退默认脚本名，防止配置驱动的脚本路径穿越。
    /// </summary>
    private static string SanitizeScriptSetting(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var text = value.Trim();
        if (text.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(text)) return fallback;
        var separatorIndex = text.LastIndexOfAny(new[] { '/', '\\' });
        if (separatorIndex >= 0)
            text = text[(separatorIndex + 1)..];
        return Services.ScriptFileStore.SanitizeScriptName(text) ?? fallback;
    }
}
