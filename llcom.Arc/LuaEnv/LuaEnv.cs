using System.Collections.Concurrent;
using Llcom.Arc.Tools;
using NLua;

namespace Llcom.Arc.LuaEnv;

/// <summary>
/// Lua 虚拟机封装。语义对齐当前主项目 llcom/LuaEnv/LuaEnv.cs，
/// 使用 NLua 作为跨平台后端。
/// </summary>
public sealed class LuaEnv : IDisposable
{
    public Lua lua;
    public event EventHandler<string>? ErrorEvent;
    public event EventHandler<string>? PrintEvent;
    public event EventHandler<bool>? StopEvent;

    private bool stop;
    private readonly ConcurrentDictionary<int, CancellationTokenSource> timerPool = new();
    private readonly ConcurrentBag<LuaTaskData> toRun = new();
    private readonly object taskLock = new();
    private LuaFunction? triggerCB;

    public LuaEnv(object? input = null)
    {
        lua = new Lua();
        lua.State.Encoding = System.Text.Encoding.UTF8;
        LuaLoader.Initial(lua, input as string ?? "script");
        // 对齐旧 llcom/LuaEnv/LuaEnv.cs:192：脚本可通过 _G['@this'] 访问宿主体。
        lua["@this"] = this;
        // head.lua 将 tiggerCB 定义为全局函数；优先取全局，回退兼容 sys.tiggerCB。
        triggerCB = lua["tiggerCB"] as LuaFunction
            ?? (lua["sys"] as LuaTable)?["tiggerCB"] as LuaFunction;

        if (input != null)
        {
            lua["input"] = input;
            // 对齐旧 llcom/LuaEnv/LuaEnv.cs:189 的 lua 全局别名，不破坏现有 input 全局。
            lua["lua"] = input;
            var script = input is string text && File.Exists(text) ? text : "";
            if (!string.IsNullOrEmpty(script)) lua.DoFile(script);
        }
    }

    public void print(string message) => PrintEvent?.Invoke(lua, message);

    public void addTigger(string type, object data) => AddTask(-1, type, data);

    private void AddTask(int id, string type, object data)
    {
        if (stop) return;
        toRun.Add(new LuaTaskData { id = id, type = type, data = data });
        RunTask();
    }

    private void RunTask()
    {
        lock (taskLock)
        {
            while (toRun.Count > 0)
            {
                try
                {
                    if (toRun.TryTake(out var task) && task != null)
                        triggerCB?.Call(task.id, task.type, task.data);
                }
                catch (Exception ex)
                {
                    ErrorEvent?.Invoke(lua, ex.Message);
                }
                if (stop) return;
            }
        }
    }

    public int StartTimer(int id, int time)
    {
        var token = new CancellationTokenSource();
        if (timerPool.ContainsKey(id)) StopTimer(id);
        timerPool.TryAdd(id, token);
        var timer = new System.Timers.Timer(Math.Max(1, time));
        timer.Elapsed += (_, __) =>
        {
            if (token.IsCancellationRequested || stop) return;
            timerPool.TryRemove(id, out var _);
            AddTask(id, "timer", (object?)null!);
            timer.Dispose();
        };
        timer.AutoReset = false;
        timer.Start();
        return 1;
    }

    public void StopTimer(int id)
    {
        if (timerPool.TryRemove(id, out var token))
            try { token.Cancel(); } catch { }
    }

    public object[] DoString(string script)
    {
        try { return lua.DoString(script); }
        catch (Exception ex)
        {
            ErrorEvent?.Invoke(lua, ex.Message);
            throw;
        }
    }

    public object[] DoFile(string file)
    {
        try { return lua.DoFile(file); }
        catch (Exception ex)
        {
            ErrorEvent?.Invoke(lua, ex.Message);
            throw;
        }
    }

    public void Dispose()
    {
        stop = true;
        foreach (var item in timerPool.Values)
            try { item.Cancel(); } catch { }
        timerPool.Clear();
        StopEvent?.Invoke(lua, true);
        lua.Dispose();
    }

    private sealed class LuaTaskData
    {
        public int id { get; set; }
        public string type { get; set; } = "";
        public object? data { get; set; }
    }
}
