using System.IO.Ports;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Models;

/// <summary>
/// 串口封装。API 和收包语义来自当前主项目 llcom/Model/Uart.cs。
/// </summary>
public sealed class Uart
{
    /// <summary>单条载荷日志最大字节数，超长包截断，避免日志行过大拖慢通信。</summary>
    private const int MaxLoggedPayloadBytes = 2048;

    /// <summary>串口读超时（毫秒）：有限值避免设备异常时无限期阻塞；TimeoutException 视为无新字节。</summary>
    public const int ReadTimeoutMs = 300;

    /// <summary>macOS termios 标准波特率（与 .NET System.IO.Ports 原生 TermiosSpeed2Rate 表一致）。</summary>
    private static readonly int[] MacOsStandardBaudRates =
        [50, 75, 110, 134, 150, 200, 300, 600, 1200, 1800, 2400, 4800, 9600,
         19200, 38400, 57600, 115200, 230400];

    private static readonly ISerialPortCatalog PortCatalog = new SerialPortCatalog();

    private static readonly byte[][] ControlSymbols = Enumerable.Range(0, 0x20)
        .Select(i => Encoding.UTF8.GetBytes(((char)(0x2400 + i)).ToString()))
        .ToArray();
    private static readonly byte[] DeleteSymbol = Encoding.UTF8.GetBytes("␡");

    public SerialPort serial = new();

    private readonly object _reconnectLock = new();
    private readonly object _readLock = new();
    private CancellationTokenSource? _reconnectCts;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;
    private string _desiredPort = "";
    private bool _userClosed;

    public event EventHandler? UartDataRecived;
    public event EventHandler? UartDataSent;
    public event EventHandler? UartDataRawSent;

    // 对齐旧 UI DataShowPage.xaml.cs:59-60 与 llcom/Model/Uart.cs:25-26,39-48：
    // 初始 RTS=false、DTR=true，OpenOnce 以该电平打开串口。
    private bool _rts = false;
    private bool _dtr = true;

    public bool Rts
    {
        get => _rts;
        set
        {
            _rts = value;
            if (serial.IsOpen) serial.RtsEnable = value;
        }
    }

    public bool Dtr
    {
        get => _dtr;
        set
        {
            _dtr = value;
            if (serial.IsOpen) serial.DtrEnable = value;
        }
    }

    public Uart()
    {
        serial.DataReceived += Serial_DataReceived;
        // 对齐旧 UI llcom/Model/Uart.cs:60-61：构造时预置初始握手电平（RTS=false、DTR=true）。
        TrySetHandshakeLines();
        LuaApis.SendChannelsRegister("uart", (data, _) =>
        {
            if (!IsOpen() || data == null) return false;
            SendData(data);
            return true;
        });
    }

    public string GetName() => serial.PortName;

    public void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        if (serial.IsOpen)
        {
            if (SerialPortCatalog.PortNamesEqual(serial.PortName, name)) return;
            Logger.AddUartLogDebug($"[setName] ignored while open: {name}");
            return;
        }

        serial.PortName = name;
        _desiredPort = name;
    }

    public bool IsOpen() => serial.IsOpen;

    /// <summary>纯逻辑：波特率取值范围与 StatusCounterService 的解析规则保持一致。</summary>
    public static bool IsBaudRateValid(int baudRate) =>
        baudRate >= StatusCounterService.MinBaudRate && baudRate <= StatusCounterService.MaxBaudRate;

    /// <summary>纯逻辑：判断是否为 macOS termios 标准波特率（非标准值依赖 IOSSIOSPEED 驱动支持）。</summary>
    public static bool IsMacOsStandardBaudRate(int baudRate) => MacOsStandardBaudRates.Contains(baudRate);

    /// <summary>纯逻辑：macOS 非标准波特率的可操作提示；标准值或越界值返回空串。</summary>
    public static string GetMacOsBaudRateHint(int baudRate) =>
        IsBaudRateValid(baudRate) && !IsMacOsStandardBaudRate(baudRate)
            ? $"macOS termios cannot set baud rate {baudRate} on this device; choose a standard rate " +
              $"({string.Join(", ", MacOsStandardBaudRates)}) or a rate supported by the USB-serial driver."
            : "";

    /// <summary>纯逻辑：热更新失败时回写配置的波特率，优先取串口实际值以保持二者一致。</summary>
    public static int ResolveRollbackBaudRate(int actualSerialBaudRate, int fallbackBaudRate) =>
        IsBaudRateValid(actualSerialBaudRate) ? actualSerialBaudRate : fallbackBaudRate;

    /// <summary>
    /// 热更新波特率，对齐旧 UI llcom/Model/Settings.cs:170-189 的
    /// "Tools.Global.uart.serial.BaudRate = value" 语义：串口已打开时立即生效。
    /// 只修改 SerialPort.BaudRate，绝不触碰 SerialPort.PortName
    /// （端口打开时设置 PortName 会抛 'PortName' cannot be set while the port is open）。
    /// 失败时把配置回滚到串口实际波特率，保证配置与串口一致且不崩溃；
    /// 串口未打开时只写配置并保存，行为与原来完全一致。
    /// </summary>
    public bool TryApplyBaudRate(int baudRate, out string message)
    {
        var setting = Global.setting;
        var failPrefix = LanguageService.Instance.T("OtherRateFail", "Custom baud rate set fail.");
        var rateText = baudRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!IsBaudRateValid(baudRate))
        {
            message = $"{failPrefix}: {rateText}";
            Logger.AddUartLogDebug($"[setBaudRate] ignored invalid value: {baudRate}");
            return false;
        }

        if (!serial.IsOpen)
        {
            setting.baudRate = baudRate;
            setting.Save();
            message = $"{LanguageService.Instance.T("ShowBaudRate", "Baud rate:")} {rateText}";
            return true;
        }

        var previous = setting.baudRate;
        try
        {
            previous = serial.BaudRate;
            serial.BaudRate = baudRate;
        }
        catch (Exception ex)
        {
            // 驱动在端口打开时可能因不支持该波特率、设备占用或非法状态抛出
            // IOException / UnauthorizedAccessException / InvalidOperationException /
            // ArgumentOutOfRangeException / NotSupportedException 等；统一兜底避免 UI 崩溃。
            int actual;
            try { actual = serial.BaudRate; } catch { actual = previous; }
            setting.baudRate = ResolveRollbackBaudRate(actual, previous);
            setting.Save();
            var hint = OperatingSystem.IsMacOS() ? GetMacOsBaudRateHint(baudRate) : "";
            message = string.IsNullOrEmpty(hint)
                ? $"{failPrefix}: {ex.Message}"
                : $"{failPrefix}: {ex.Message}. {hint}";
            Logger.AddUartLogDebug($"[setBaudRate] live update failed: {ex.Message}");
            return false;
        }

        setting.baudRate = baudRate;
        setting.Save();
        message = $"{LanguageService.Instance.T("ShowBaudRate", "Baud rate:")} {rateText}";
        Logger.AddUartLogDebug($"[setBaudRate] live update: {previous} -> {baudRate}");
        return true;
    }

    public bool TryApplyBaudRate(int baudRate) => TryApplyBaudRate(baudRate, out _);

    /// <summary>可在串口打开时热更新的奇偶校验/数据位/停止位。</summary>
    public enum SerialParam
    {
        Parity,
        DataBits,
        StopBits,
    }

    /// <summary>Unix termios 不支持 Parity.Mark/Space（会退化为 None）。</summary>
    public static bool SupportsMarkSpaceParity => OperatingSystem.IsWindows();

    /// <summary>Unix termios 不支持 StopBits.OnePointFive（会退化为 Two）。</summary>
    public static bool SupportsOnePointFiveStopBits => OperatingSystem.IsWindows();

    /// <summary>当前平台可用的 Parity 取值，供设置页与 MCP schema 收敛选项。</summary>
    public static int[] SupportedParityValues => SupportsMarkSpaceParity
        ? [(int)Parity.None, (int)Parity.Odd, (int)Parity.Even, (int)Parity.Mark, (int)Parity.Space]
        : [(int)Parity.None, (int)Parity.Odd, (int)Parity.Even];

    /// <summary>当前平台可用的 StopBits 取值，供设置页与 MCP schema 收敛选项。</summary>
    public static int[] SupportedStopBitValues => SupportsOnePointFiveStopBits
        ? [(int)StopBits.One, (int)StopBits.Two, (int)StopBits.OnePointFive]
        : [(int)StopBits.One, (int)StopBits.Two];

    /// <summary>纯逻辑：校验串口参数取值是否合法且受当前平台支持。</summary>
    public static bool IsSerialParamValid(SerialParam param, int value) => param switch
    {
        SerialParam.Parity => SupportedParityValues.Contains(value),
        SerialParam.DataBits => value >= 5 && value <= 8,
        SerialParam.StopBits => SupportedStopBitValues.Contains(value),
        _ => false,
    };

    /// <summary>纯逻辑：Unix 不支持的 Mark/Space/1.5 停止位给出明确可操作提示。</summary>
    public static string GetSerialParamPlatformHint(SerialParam param, int value)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (param == SerialParam.Parity && (value == (int)Parity.Mark || value == (int)Parity.Space))
                return $"Parity {value} (Mark/Space) is not supported on Unix termios; use None(0), Odd(1) or Even(2).";
            if (param == SerialParam.StopBits && value == (int)StopBits.OnePointFive)
                return "StopBits.OnePointFive (3) is not supported on Unix termios; use One(1) or Two(2).";
        }
        return "";
    }

    /// <summary>
    /// 热更新串口参数，对齐旧 UI llcom/View/SettingWindow.xaml.cs:236-259 与
    /// llcom/Model/Settings.cs:278-352：串口已打开时立即写 serial.Parity/DataBits/StopBits。
    /// 只修改对应 SerialPort 属性，绝不触碰 PortName；仅当串口写入成功后才更新并保存配置，
    /// 因此驱动抛异常时配置自然保持原值（回滚），并返回错误提示供 UI 展示。
    /// 串口未打开时只写配置并保存。
    /// </summary>
    public bool TryApplySerialParam(SerialParam param, int value, out string message)
    {
        var setting = Global.setting;
        var name = param switch
        {
            SerialParam.Parity => "Parity",
            SerialParam.DataBits => "DataBits",
            SerialParam.StopBits => "StopBits",
            _ => "Serial",
        };
        message = $"{name}: {value}";
        if (!IsSerialParamValid(param, value))
        {
            var hint = GetSerialParamPlatformHint(param, value);
            message = string.IsNullOrEmpty(hint) ? $"{name} invalid value: {value}" : hint;
            Logger.AddUartLogDebug($"[set{name}] ignored invalid value: {value}");
            return false;
        }

        if (!serial.IsOpen)
        {
            WriteSerialParamSetting(setting, param, value);
            setting.Save();
            return true;
        }

        try
        {
            switch (param)
            {
                case SerialParam.Parity:
                    serial.Parity = (Parity)value;
                    break;
                case SerialParam.DataBits:
                    serial.DataBits = value;
                    break;
                case SerialParam.StopBits:
                    serial.StopBits = (StopBits)value;
                    break;
            }
        }
        catch (Exception ex)
        {
            // 失败时确保配置回滚到串口实际值（若实际值不可读则回滚到原配置值）。
            var previous = ReadSerialParamSetting(setting, param);
            int actual;
            try { actual = ReadSerialParam(param); }
            catch { actual = previous; }
            WriteSerialParamSetting(setting, param, IsSerialParamValid(param, actual) ? actual : previous);
            setting.Save();
            message = $"{name} live update failed: {ex.Message}";
            Logger.AddUartLogDebug($"[set{name}] live update failed: {ex.Message}");
            return false;
        }

        WriteSerialParamSetting(setting, param, value);
        setting.Save();
        Logger.AddUartLogDebug($"[set{name}] live update: {value}");
        return true;
    }

    private static int ReadSerialParamSetting(Settings setting, SerialParam param) => param switch
    {
        SerialParam.Parity => setting.parity,
        SerialParam.DataBits => setting.dataBits,
        SerialParam.StopBits => setting.stopBit,
        _ => 0,
    };

    private static void WriteSerialParamSetting(Settings setting, SerialParam param, int value)
    {
        switch (param)
        {
            case SerialParam.Parity: setting.parity = value; break;
            case SerialParam.DataBits: setting.dataBits = value; break;
            case SerialParam.StopBits: setting.stopBit = value; break;
        }
    }

    private int ReadSerialParam(SerialParam param) => param switch
    {
        SerialParam.Parity => (int)serial.Parity,
        SerialParam.DataBits => serial.DataBits,
        SerialParam.StopBits => (int)serial.StopBits,
        _ => 0,
    };

    public void Open()
    {
        OpenOnce();
        _userClosed = false;
        StartAutoReconnect();
    }

    public void Close()
    {
        _userClosed = true;
        StopAutoReconnect();
        StopReadTask();
        if (serial.IsOpen)
        {
            RefreshSerialDevice();
            serial.Close();
        }
    }

    private void OpenOnce()
    {
        if (serial.IsOpen) return;
        if (string.IsNullOrEmpty(serial.PortName) && !string.IsNullOrEmpty(_desiredPort))
            serial.PortName = _desiredPort;
        RefreshSerialDevice();

        var baudRate = Global.setting.baudRate;
        var parity = Global.setting.parity;
        var stopBit = Global.setting.stopBit;
        // 跨平台配置兼容：Unix termios 不支持 Mark/Space 与 1.5 停止位，避免驱动静默降级。
        if (!IsSerialParamValid(SerialParam.Parity, parity))
        {
            Logger.AddUartLogDebug($"[open] unsupported parity {parity} on this platform, fallback to None");
            parity = (int)Parity.None;
        }
        if (!IsSerialParamValid(SerialParam.StopBits, stopBit))
        {
            Logger.AddUartLogDebug($"[open] unsupported stopBit {stopBit} on this platform, fallback to One");
            stopBit = (int)StopBits.One;
        }
        try
        {
            serial.BaudRate = baudRate;
            serial.Parity = (Parity)parity;
            serial.DataBits = Global.setting.dataBits;
            serial.StopBits = (StopBits)stopBit;
            // 有限读超时避免设备异常时无限期阻塞；读循环把 TimeoutException 视为无新字节。
            serial.ReadTimeout = ReadTimeoutMs;
            // 对齐旧 UI llcom/Model/Uart.cs:136-137：打开前预置握手电平，避免设备首帧期间 RTS/DTR 电平跳变。
            TrySetHandshakeLines();
            serial.Open();
        }
        catch (Exception ex) when (OperatingSystem.IsMacOS()
            && ex is ArgumentException or IOException
            && !string.IsNullOrEmpty(GetMacOsBaudRateHint(baudRate)))
        {
            throw new ArgumentException($"{ex.Message}. {GetMacOsBaudRateHint(baudRate)}", nameof(baudRate), ex);
        }
        // 打开后再确认一次，保持当前 RTS/DTR 语义并兼容忽略打开前设置的驱动。
        TrySetHandshakeLines();
        _desiredPort = serial.PortName;
        StartReadTask();
    }

    /// <summary>保证任意时刻只有一个读任务；已有未取消的读任务时直接复用。</summary>
    private void StartReadTask()
    {
        lock (_readLock)
        {
            if (_readTask != null && !_readTask.IsCompleted
                && _readCts != null && !_readCts.IsCancellationRequested)
                return;
            _readCts?.Dispose();
            _readCts = new CancellationTokenSource();
            var token = _readCts.Token;
            _readTask = Task.Run(() => ReadData(token));
        }
    }

    /// <summary>取消并唤醒读任务，有限等待其退出以免阻塞 UI 线程。</summary>
    private void StopReadTask()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_readLock)
        {
            cts = _readCts;
            task = _readTask;
        }
        cts?.Cancel();
        try { WaitUartReceive.Set(); } catch { }
        if (task != null)
        {
            try { task.Wait(TimeSpan.FromMilliseconds(300)); } catch { }
        }
    }

    /// <summary>逐项设置握手电平，try/catch 兼容部分驱动在端口关闭时拒绝设置 RtsEnable/DtrEnable，并记入调试日志。</summary>
    private void TrySetHandshakeLines()
    {
        try { serial.RtsEnable = _rts; }
        catch (Exception ex) { Logger.AddUartLogDebug($"[setRtsEnable] {ex.Message}"); }
        try { serial.DtrEnable = _dtr; }
        catch (Exception ex) { Logger.AddUartLogDebug($"[setDtrEnable] {ex.Message}"); }
    }

    private void StartAutoReconnect()
    {
        lock (_reconnectLock)
        {
            if (_reconnectCts != null) return;
            _reconnectCts = new CancellationTokenSource();
            var token = _reconnectCts.Token;
            _ = Task.Run(async () =>
            {
                var delayMs = 1000;
                while (!token.IsCancellationRequested && !Global.isMainWindowsClosed)
                {
                    await Task.Delay(delayMs, token).ConfigureAwait(false);
                    if (!SerialAutoReconnectPolicy.ShouldReconnect(
                            _userClosed,
                            Global.setting.autoReconnect,
                            IsOpen(),
                            _desiredPort,
                            PortCatalog.ListPorts()))
                    {
                        delayMs = 1000;
                        continue;
                    }
                    try
                    {
                        OpenOnce();
                        Logger.AddUartLogInfo($"auto reconnect: {_desiredPort}");
                        delayMs = 1000;
                    }
                    catch (Exception ex)
                    {
                        Logger.AddUartLogDebug($"auto reconnect failed: {ex.Message}");
                        delayMs = Math.Min(delayMs * 2, 8000);
                    }
                }
            }, token);
        }
    }

    private void StopAutoReconnect()
    {
        lock (_reconnectLock)
        {
            _reconnectCts?.Cancel();
            _reconnectCts?.Dispose();
            _reconnectCts = null;
        }
    }

    public void SendData(byte[] data, byte[]? dataRaw = null)
    {
        if (!serial.IsOpen || data.Length == 0) return;
        serial.Write(data, 0, data.Length);
        Global.setting.SentCount += data.Length;
        // 计数通知与 showSend 展示解耦，确保关闭“显示发送数据”后状态栏 TX 仍更新。
        Global.setting.NotifyCountersChanged();
        EmitSentData(data, dataRaw);
    }

    /// <summary>
    /// 发送后的去重与展示。对齐旧 UI llcom/Model/Uart.cs:199-225 与
    /// MainWindow.Uart_UartDataSent/Uart_UartDataRawSent：
    /// 仅由本处统一驱动 TX/Raw 展示，发送页面不再额外调用 Logger.ShowData。
    /// 与串口写入解耦，便于不依赖真实硬件的事件模拟验证。
    /// </summary>
    public void EmitSentData(byte[] data, byte[]? dataRaw)
    {
        if (ShouldEmitRaw(data, dataRaw) && Global.setting.showSendRaw)
        {
            UartDataRawSent?.Invoke(dataRaw!, EventArgs.Empty);
            // 对齐旧 llcom/Tools/Global.cs:358-362 的 Raw<- / [Raw HEX] 文件日志。
            LogUartPayload("Raw<-", dataRaw!, false);
            LogUartPayload("[Raw HEX]", dataRaw!, true);
        }
        if (Global.setting.showSend)
        {
            UartDataSent?.Invoke(data, EventArgs.Empty);
            Logger.ShowData(data, true);
            // 对齐旧 llcom/Tools/Global.cs:353-357 的 <- / [HEX] 文件日志。
            LogUartPayload("<-", data, false);
            LogUartPayload("[HEX]", data, true);
        }
    }

    /// <summary>把真实收发载荷写入文件日志（文本与 HEX 两种形式，超长包截断保护）。</summary>
    private static void LogUartPayload(string prefix, byte[] data, bool hex)
    {
        if (data == null || data.Length == 0) return;
        var truncated = data.Length > MaxLoggedPayloadBytes;
        var view = truncated ? data.AsSpan(0, MaxLoggedPayloadBytes).ToArray() : data;
        var suffix = truncated ? $"...(truncated {data.Length - MaxLoggedPayloadBytes} bytes)" : "";
        if (hex)
            Logger.AddUartLogDebug($"{prefix}{Global.Byte2Hex(view, " ")}{suffix}");
        else
            Logger.AddUartLogInfo($"{prefix}{Byte2Readable(view)}{suffix}");
    }

    /// <summary>对齐旧 llcom/Tools/Global.cs:440-487 的 Byte2Readable：控制字符转可见符号。</summary>
    private static string Byte2Readable(byte[] data)
    {
        var setting = Global.setting;
        var encoding = Global.GetEncoding();
        try
        {
            if (!setting.EnableSymbol || setting.encoding != 65001)
                return encoding.GetString(data.Where(b => b != 0).ToArray());

            var bytes = new List<byte>(data.Length);
            foreach (var b in data)
            {
                if (b <= 0x1f) bytes.AddRange(ControlSymbols[b]);
                else if (b == 0x7f) bytes.AddRange(DeleteSymbol);
                else bytes.Add(b);
            }
            return encoding.GetString(bytes.ToArray());
        }
        catch { return ""; }
    }

    /// <summary>
    /// 判断原始发送数据是否需要单独展示：仅当 dataRaw 非空且与 data 内容不同时返回 true。
    /// 与旧 UI Uart.SendData 的逐字节比较去重一致。
    /// </summary>
    public static bool ShouldEmitRaw(byte[] data, byte[]? dataRaw)
    {
        if (dataRaw is null) return false;
        if (dataRaw.Length != data.Length) return true;
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] != dataRaw[i]) return true;
        }
        return false;
    }

    public EventWaitHandle WaitUartReceive { get; } = new AutoResetEvent(true);

    private void RefreshSerialDevice()
    {
        if (!string.IsNullOrEmpty(serial.PortName) && serial.IsOpen == false)
        {
            var current = PortCatalog.ListPorts();
            if (!SerialPortCatalog.ContainsPort(current, serial.PortName))
                Logger.AddUartLogDebug("[refreshSerialDevice] port missing");
        }
    }

    private void Serial_DataReceived(object sender, SerialDataReceivedEventArgs e) => WaitUartReceive.Set();

    private void ReadData(CancellationToken token)
    {
        var handles = new WaitHandle[] { WaitUartReceive, token.WaitHandle };
        WaitUartReceive.Reset();
        try
        {
            while (!token.IsCancellationRequested && !Global.isMainWindowsClosed)
            {
                var signaled = WaitHandle.WaitAny(handles, 100);
                if (signaled == 1 || token.IsCancellationRequested || Global.isMainWindowsClosed) return;
                // 事件到达或 100ms 兜底轮询（防止事件丢失导致永久阻塞）。

                if (token.WaitHandle.WaitOne(Global.setting.timeout > 0 ? Global.setting.timeout : 10)) return;
                var result = new List<byte>();

                while (serial.IsOpen && !token.IsCancellationRequested)
                {
                    try
                    {
                        var length = serial.BytesToRead;
                        if (length == 0) break;
                        var buffer = new byte[length];
                        var read = serial.Read(buffer, 0, length);
                        if (read == 0) break;
                        result.AddRange(buffer.Take(read));
                    }
                    catch (TimeoutException)
                    {
                        // ReadTimeout 到期仅表示本次无新字节，继续等待下一轮事件/轮询。
                        break;
                    }
                    catch { break; }

                    if (result.Count > Global.setting.maxLength) break;
                    if (Global.setting.bitDelay && Global.setting.timeout > 0)
                    {
                        if (token.WaitHandle.WaitOne(Global.setting.timeout)) return;
                    }
                    else if (Global.setting.timeout < 0)
                    {
                        if (token.WaitHandle.WaitOne(10)) return;
                    }
                }

                if (token.IsCancellationRequested || Global.isMainWindowsClosed) return;
                Global.setting.ReceivedCount += result.Count;
                // 与 TX 计数一致：RX 计数变更独立于显示/日志开关通知状态栏。
                Global.setting.NotifyCountersChanged();
                if (result.Count == 0) continue;

                try
                {
                    var data = result.ToArray();
                    UartDataRecived?.Invoke(data, EventArgs.Empty);
                    Logger.ShowData(data, false);
                    // 对齐旧 llcom/Tools/Global.cs:369-373 的 -> / [HEX] 文件日志。
                    LogUartPayload("->", data, false);
                    LogUartPayload("[HEX]", data, true);
                    LuaApis.SendChannelsReceived("uart", data);
                }
                catch { }
            }
        }
        catch (ObjectDisposedException)
        {
            // 关闭时取消令牌或串口被释放，直接退出读任务。
        }
    }
}
