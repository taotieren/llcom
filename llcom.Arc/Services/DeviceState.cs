using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 跨页面共享设备状态。事件语义来自当前主项目 Logger/Uart/LuaApis。
/// </summary>
public sealed class DeviceState : IDisposable
{
    private const int MaxEntries = 12;
    // 对齐旧 UI PlotPage.xaml.cs:34 的 1000 点上限，并与 PlotRenderService.MaxPoints 保持一致。
    private const int MaxPoints = 1000;
    // 曲线广播合并窗口（约 20 FPS）：apiAddPoint 高频逐点写入时把 Changed/PointsChanged 合并为
    // 前沿 + 尾沿事件，避免 1000 点触发 1000 次全 UI 重建，同时保证曲线及时刷新并渲染到最后一个点。
    private const int PlotNotifyIntervalMs = 50;
    // 对齐旧 UI MainWindow.LuaLogPrintTask：累计 1000 行后自动清屏并提示查看 log/lua.log。
    private const int MaxLuaLogs = 1000;

    private readonly object _lock = new();
    private readonly object _notifyLock = new();
    private long _lastPlotNotifyMs;
    private bool _hasPlotNotify;
    private bool _plotNotifyPending;
    private System.Threading.Timer? _plotNotifyTimer;
    private bool _disposed;
    private readonly List<string> _entries = new();
    private readonly List<string> _luaLogs = new();
    private readonly List<TrafficEntry> _traffic = new();
    private readonly List<LinePlotPoint> _points = new();
    private bool _luaLogPaused;

    public static DeviceState Shared { get; } = new();

    private DeviceState()
    {
        Global.uart.UartDataRecived += OnUartDataReceived;
        Global.uart.UartDataSent += OnUartDataSent;
        Global.uart.UartDataRawSent += OnUartDataRawSent;
        Logger.DataShowTask += OnDataShow;
        Logger.DataClearEvent += OnDataClear;
        LuaApis.PrintLuaLog += OnLuaLog;
        LuaApis.LinePlotAdd += OnLinePlot;
    }

    public event EventHandler? Changed;

    /// <summary>
    /// 曲线点专用事件：由 PlotPage 订阅，与通用 <see cref="Changed"/> 一起按时间窗口合并广播。
    /// 其余页面只订阅 <see cref="Changed"/>，不再为逐点打点各自重建。
    /// </summary>
    public event EventHandler? PointsChanged;

    public IReadOnlyList<string> Entries
    {
        get
        {
            lock (_lock)
                return _entries.ToArray();
        }
    }

    public IReadOnlyList<TrafficEntry> Traffic
    {
        get
        {
            lock (_lock)
                return _traffic.ToArray();
        }
    }

    public IReadOnlyList<LinePlotPoint> Points
    {
        get
        {
            lock (_lock)
                return _points.ToArray();
        }
    }

    /// <summary>
    /// LuaApis.PrintLog 的真实日志正文（按时间顺序），供 LuaPage 显示。
    /// 与 Entries/Traffic 分离，避免高频 Lua print 挤占通用状态条目。
    /// </summary>
    public IReadOnlyList<string> LuaLogs
    {
        get
        {
            lock (_lock)
                return _luaLogs.ToArray();
        }
    }

    /// <summary>
    /// 暂停 Lua 日志追加（旧 UI luaLogPrintable 语义），已收集日志仍保留可见。
    /// </summary>
    public bool LuaLogPaused
    {
        get
        {
            lock (_lock)
                return _luaLogPaused;
        }
        set
        {
            lock (_lock)
                _luaLogPaused = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ClearLuaLogs()
    {
        lock (_lock)
            _luaLogs.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool LuaRunning => LuaRunEnv.isRunning;

    public void Add(string message)
    {
        lock (_lock)
        {
            _entries.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
            if (_entries.Count > MaxEntries)
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 清空收发日志与流量记录，但保留曲线点。
    /// 对齐旧 UI MainWindow.xaml.cs:730-733 -> Tools/Logger.cs:19-22 的 ClearData，
    /// 其唯一订阅者 DataShowPage.xaml.cs:49-53 只清 MainList/MainTextBox；
    /// 曲线点由 PlotPage.ClearButton_Click 独立清零（见 <see cref="ClearPoints"/>）。
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _traffic.Clear();
        }
        // 清空是离散操作：取消挂起的合并通知并立即广播，保证界面即时反映空状态。
        ResetPlotNotify();
        EmitPlotEvents();
    }

    /// <summary>
    /// 仅清空曲线点，对齐旧 UI PlotPage.ClearButton_Click 只清零曲线自身数组；
    /// 不影响主收发日志条目与流量记录。
    /// </summary>
    public void ClearPoints()
    {
        lock (_lock)
            _points.Clear();
        ResetPlotNotify();
        EmitPlotEvents();
    }

    public void Dispose()
    {
        lock (_notifyLock)
        {
            if (_disposed) return;
            _disposed = true;
            _plotNotifyTimer?.Dispose();
            _plotNotifyTimer = null;
        }
        Global.uart.UartDataRecived -= OnUartDataReceived;
        Global.uart.UartDataSent -= OnUartDataSent;
        Global.uart.UartDataRawSent -= OnUartDataRawSent;
        Logger.DataShowTask -= OnDataShow;
        Logger.DataClearEvent -= OnDataClear;
        LuaApis.PrintLuaLog -= OnLuaLog;
        LuaApis.LinePlotAdd -= OnLinePlot;
    }

    /// <summary>
    /// 原始发送数据事件。语义对齐旧 UI MainWindow.Uart_UartDataRawSent：
    /// 使用本地化标题 + Logger.ShowRawData 生成带标题的 Raw 流量条目。
    /// 是否产生该事件由 Uart.SendData 内部的 showSendRaw 设置决定，此处不重复判断。
    /// </summary>
    private void OnUartDataRawSent(object? sender, EventArgs e)
    {
        if (sender is not byte[] raw) return;
        var title = LanguageService.Instance.T("RawDataSentTitle", "Raw data");
        Logger.ShowRawData(title, raw, true);
    }

    private void OnUartDataReceived(object? sender, EventArgs e) =>
        Add($"UART RX ({Global.setting.ReceivedCount} bytes)");

    private void OnUartDataSent(object? sender, EventArgs e) =>
        Add($"UART TX ({Global.setting.SentCount} bytes)");

    /// <summary>
    /// LuaApis.PrintLog 将 "[HH:mm:ss:ffff] + 日志正文" 作为 sender 传入（EventArgs 为空），
    /// 语义对齐旧 UI MainWindow.LuaApis_PrintLuaLog 从 sender 取真实日志文本。
    /// </summary>
    private void OnLuaLog(object? sender, EventArgs e)
    {
        if (sender is not string text || string.IsNullOrEmpty(text)) return;

        lock (_lock)
        {
            if (_luaLogPaused) return;
            if (_luaLogs.Count >= MaxLuaLogs)
            {
                _luaLogs.Clear();
                _luaLogs.Add("Lua log too long, auto clear.\r\nmore logs see log/lua.log");
            }
            _luaLogs.Add(text);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDataShow(object? sender, DataShow item)
    {
        var data = item.data ?? Array.Empty<byte>();
        // Raw 条目用 color 表达方向（Logger.ShowRawData: send ? "red" : "green"）。
        // 旧 UI 的 Raw 数据不经过接收脚本转换，且按发送方向着色，这里保持一致。
        var raw = item as DataShowRaw;
        var send = raw is not null
            ? string.Equals(raw.color, "red", StringComparison.OrdinalIgnoreCase)
            : item is DataShowPara para && para.send;
        var title = raw is not null && !string.IsNullOrEmpty(raw.title)
            ? raw.title
            : send ? "TX" : "RX";

        // 对齐旧 UI DataShowPage.xaml.cs:81,99-112,189-256：仅分包模式（timeout >= 0）
        // 下普通 DataShow(byte[], time, sent) 的接收方向执行 recvScript；
        // 连续模式（timeout < 0）直接显示原始字节，带标题的 DataShowRaw
        //（Network/MQTT/USB/NetLab 等）也不经接收脚本转换。
        if (Global.setting.timeout >= 0 && raw is null && !send && data.Length > 0)
            data = ReceiveConvertService.Convert(data);

        Add($"{title}: {data.Length} bytes");

        lock (_lock)
        {
            _traffic.Insert(0, new TrafficEntry(
                item.time,
                send,
                title,
                TrafficFormatter.Format(data, Global.setting.EnableSymbol),
                // 对齐旧 UI DataShowPage.xaml.cs:224-229,243-250：Byte2Hex(temp, " ", len) 全量转换。
                // 对齐旧 UI DataShowPage.xaml.cs:106-126,259-289：收发历史无条数上限，
                // 单包保护由 Uart.ReadData 的 maxLength（默认 10240）承担。
                Global.Byte2Hex(data, " ", data.Length),
                data,
                raw is not null));
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDataClear(object? sender, EventArgs e) => Clear();

    private void OnLinePlot(object? sender, LinePlotPoint point)
    {
        lock (_lock)
        {
            _points.Add(point);
            if (_points.Count > MaxPoints)
                _points.RemoveAt(0);
        }
        NotifyPlotChanged();
    }

    /// <summary>
    /// 曲线点广播合并：首个点（或距上次广播超过窗口）立即同步广播，保留单点 AddPoint 时
    /// Changed/PointsChanged 同步触发的语义；窗口内的后续点只排一个尾沿定时器统一广播。
    /// </summary>
    private void NotifyPlotChanged()
    {
        lock (_notifyLock)
        {
            if (_disposed) return;
            var now = Environment.TickCount64;
            var elapsed = _hasPlotNotify ? now - _lastPlotNotifyMs : PlotNotifyIntervalMs;
            if (!_plotNotifyPending && elapsed >= PlotNotifyIntervalMs)
            {
                _lastPlotNotifyMs = now;
                _hasPlotNotify = true;
            }
            else
            {
                if (!_plotNotifyPending)
                {
                    _plotNotifyPending = true;
                    _plotNotifyTimer ??= new System.Threading.Timer(OnPlotNotifyTimer, null, Timeout.Infinite, Timeout.Infinite);
                    _plotNotifyTimer.Change(Math.Max(1, (int)(PlotNotifyIntervalMs - Math.Max(0, elapsed))), Timeout.Infinite);
                }
                return;
            }
        }
        EmitPlotEvents();
    }

    private void OnPlotNotifyTimer(object? state)
    {
        lock (_notifyLock)
        {
            if (_disposed) return;
            _plotNotifyPending = false;
            _lastPlotNotifyMs = Environment.TickCount64;
            _hasPlotNotify = true;
        }
        EmitPlotEvents();
    }

    private void ResetPlotNotify()
    {
        lock (_notifyLock)
        {
            _plotNotifyPending = false;
            _hasPlotNotify = false;
            _plotNotifyTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void EmitPlotEvents()
    {
        PointsChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

}
