using System.Collections.Concurrent;
using System.Text;
using Llcom.Arc.Tools;
using NLua;

namespace Llcom.Arc.LuaEnv;

/// <summary>
/// 常驻脚本运行环境。语义对齐当前主项目 llcom/LuaEnv/LuaRunEnv.cs。
/// </summary>
public static class LuaRunEnv
{
    public static event EventHandler? LuaRunError;

    public static bool isRunning;
    public static bool canRun;

    private static Lua? _lua;
    private static CancellationTokenSource? _tokenSource;
    private static readonly ConcurrentDictionary<int, (CancellationTokenSource Cts, System.Timers.Timer Timer)> Pool = new();
    private static readonly ConcurrentBag<LuaPool> ToRun = new();
    private static LuaFunction? _triggerCB;
    private static readonly object Lock = new();
    private static int _triggerThread; // 当前执行 Lua 回调的线程 ID，0 表示空闲

    public static void RunCommand(string command) => AddTrigger(-1, "cmd", Encoding.UTF8.GetBytes(command));

    public static void ChannelReceived(string channel, object data) => AddTrigger(-1, channel, data);

    private static void AddTrigger(int id, string type, object? data)
    {
        if (!isRunning) return;
        ToRun.Add(new LuaPool { id = id, type = type, data = data });
        RunTrigger();
    }

    /// <summary>
    /// 非重入单消费者：锁内只出队，回调在锁外执行。这样 apiSend/apiInputBox 再次触发
    /// AddTrigger 时只会把事件入队，不会因 Monitor 可重入形成嵌套递归，新事件由外层循环消费。
    /// </summary>
    private static void RunTrigger()
    {
        if (!canRun || _lua == null) return;
        lock (Lock)
        {
            // 回调线程内重入时直接返回，事件留在 ToRun 由外层循环消费，避免嵌套递归。
            if (_triggerThread == Environment.CurrentManagedThreadId) return;
            // 等待当前消费者排空队列后再接管，防止新入队事件在消费者退出瞬间被漏掉。
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (_triggerThread != 0 && DateTime.UtcNow < deadline)
                Monitor.Wait(Lock, 50);
            if (_triggerThread != 0 || !canRun || _lua == null || _triggerCB == null
                || _tokenSource?.IsCancellationRequested == true)
                return;
            _triggerThread = Environment.CurrentManagedThreadId;
        }
        try
        {
            while (true)
            {
                LuaPool? item;
                LuaFunction cb;
                lock (Lock)
                {
                    if (!canRun || _lua == null || _triggerCB == null
                        || _tokenSource?.IsCancellationRequested == true
                        || !ToRun.TryTake(out item) || item == null)
                        break;
                    cb = _triggerCB;
                }
                try { cb.Call(item.id, item.type, item.data); }
                catch (Exception ex) { LuaApis.PrintLog("回调报错：\r\n" + ex); }
            }
        }
        finally
        {
            lock (Lock)
            {
                _triggerThread = 0;
                Monitor.PulseAll(Lock);
            }
        }
    }

    public static int StartTimer(int id, int time)
    {
        StopTimer(id);
        var cts = new CancellationTokenSource();
        var timer = new System.Timers.Timer(Math.Max(1, time)) { AutoReset = false };
        if (!Pool.TryAdd(id, (cts, timer)))
        {
            cts.Dispose();
            timer.Dispose();
            return StartTimer(id, time);
        }
        timer.Elapsed += (_, __) =>
        {
            if (cts.IsCancellationRequested || !isRunning) return;
            if (!Pool.TryRemove(id, out var entry)) return; // 已被 StopTimer 停止
            try { entry.Cts.Cancel(); } catch { }
            entry.Cts.Dispose();
            entry.Timer.Dispose();
            AddTrigger(id, "timer", (object?)null!);
        };
        timer.Start();
        return 1;
    }

    public static void StopTimer(int id)
    {
        if (Pool.TryRemove(id, out var entry))
        {
            try { entry.Cts.Cancel(); } catch { }
            entry.Cts.Dispose();
            entry.Timer.Dispose();
        }
    }

    private static void DisposeTimers()
    {
        foreach (var id in Pool.Keys)
            StopTimer(id);
        Pool.Clear();
    }

    public static void StopLua(string error)
    {
        LuaRunError?.Invoke(null, EventArgs.Empty);
        if (!string.IsNullOrEmpty(error))
            LuaApis.PrintLog("lua代码报错了：\r\n" + error);
        else
            LuaApis.PrintLog("lua代码已停止");

        isRunning = false;
        canRun = false;
        _tokenSource?.Cancel();
        _tokenSource?.Dispose();
        _tokenSource = null;
        DisposeTimers();
        lock (Lock)
        {
            WaitTriggerExitLocked();
            DisposeSessionLocked();
        }
    }

    /// <summary>在 Lock 内等待正在执行的回调退出；同一线程回调内重入 StopLua/New 时不等待以避免自死锁。</summary>
    private static void WaitTriggerExitLocked()
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (_triggerThread != 0 && _triggerThread != Environment.CurrentManagedThreadId
               && DateTime.UtcNow < deadline)
            Monitor.Wait(Lock, 50);
    }

    private static void DisposeSessionLocked()
    {
        while (ToRun.TryTake(out _)) { }
        try { _triggerCB?.Dispose(); } catch { }
        try { _lua?.Dispose(); } catch { }
        _triggerCB = null;
        _lua = null;
    }

    public static void New(string file)
    {
        CancellationToken token;
        // 串行化启停：先取消并释放旧会话，防止旧后台自旋任务与新任务并发初始化静态状态。
        lock (Lock)
        {
            isRunning = false;
            canRun = false;
            var previous = _tokenSource;
            var current = new CancellationTokenSource();
            _tokenSource = current;
            try { previous?.Cancel(); } catch { }
            try { previous?.Dispose(); } catch { }
            WaitTriggerExitLocked();
            DisposeTimers();
            DisposeSessionLocked();
            token = _tokenSource.Token;
        }

        var fullPath = Path.Combine(Global.ProfilePath, file);
        if (!File.Exists(fullPath))
        {
            StopLua("文件不存在：" + fullPath);
            return;
        }

        lock (Lock)
        {
            if (token.IsCancellationRequested) return; // 期间已有新的 New/StopLua
            isRunning = true;
            canRun = false;
        }

        _ = Task.Run(() =>
        {
            while (!canRun)
            {
                if (token.IsCancellationRequested) return;
                Thread.Sleep(50);
            }
            if (token.IsCancellationRequested) return;
            try
            {
                var lua = new Lua();
                lua.State.Encoding = Encoding.UTF8;
                lock (Lock)
                {
                    if (token.IsCancellationRequested)
                    {
                        lua.Dispose();
                        return;
                    }
                    _lua = lua;
                    lua["runType"] = "script";
                    LuaLoader.Initial(lua);
                    // head.lua 将 tiggerCB 定义为全局函数；优先取全局，回退兼容 sys.tiggerCB。
                    _triggerCB = lua["tiggerCB"] as LuaFunction
                        ?? (lua["sys"] as LuaTable)?["tiggerCB"] as LuaFunction;
                    var module = file.Replace('/', '.').Replace('\\', '.');
                    if (module.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        module = module[..^4];
                    // 控制字符在 Lua 中无合法转义（JSON 的 \uXXXX 不受支持），直接拒绝；
                    // 其余字符（含中文、引号、反斜杠）由 JsonConvert.ToString 安全转义为 Lua 字符串字面量，
                    // 避免文件名拼接导致 require 注入或语法错误。
                    if (module.Any(char.IsControl))
                        throw new ArgumentException("Invalid script module name.", nameof(file));
                    lua.DoString("require " + Newtonsoft.Json.JsonConvert.ToString(module));
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    StopLua(ex.ToString());
            }
        }, token);
    }

    private sealed class LuaPool
    {
        public int id { get; set; }
        public string type { get; set; } = "";
        public object? data { get; set; }
    }
}
