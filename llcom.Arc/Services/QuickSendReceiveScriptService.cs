using Llcom.Arc.Models;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 快捷发送"接收脚本"临时切换与恢复链路。
/// 语义对齐旧 UI MainWindow.recvScriptBackup / knowSendDataButton_click：
/// 有 recvScriptPath 时临时切换接收脚本；无脚本或常规发送时恢复备份脚本。
/// 与旧 UI 的区别：增加空闲超时兜底，避免临时脚本永久滞留。
/// 注：数据接收时 LuaLoader.Run 仍只注入 uartData（与当前旧 UI 91f347a 一致）。
/// </summary>
public static class QuickSendReceiveScriptService
{
    public const string DefaultScript = "default";
    public const string ScriptPath = "user_script_recv_convert/";

    /// <summary>无响应时自动恢复备份脚本的空闲时间。</summary>
    private static readonly TimeSpan RestoreIdleTimeout = TimeSpan.FromSeconds(30);

    private static readonly object Gate = new();

    [ThreadStatic]
    private static bool _suppressSendRestore;

    private static string _backupScript = NormalizeName(Global.setting.recvScript);
    private static QuickSendReceiveContext? _active;
    private static Timer? _restoreTimer;
    private static bool _hooked;

    static QuickSendReceiveScriptService()
    {
        HookLogger();
    }

    /// <summary>当前生效的接收脚本名：激活期返回临时脚本，否则返回备份脚本。</summary>
    public static string EffectiveScript
    {
        get
        {
            lock (Gate)
            {
                if (_active == null)
                    _backupScript = NormalizeName(Global.setting.recvScript);
                return _active?.Script ?? _backupScript;
            }
        }
    }

    /// <summary>供设置页在切换接收脚本时显式同步备份脚本。</summary>
    public static void UpdateBackup(string script)
    {
        lock (Gate)
        {
            _backupScript = NormalizeName(script);
            if (_active == null)
                Global.setting.recvScript = _backupScript;
        }
    }

    /// <summary>
    /// 快捷发送前校验并临时切换接收脚本。返回 null 表示没有有效脚本（已恢复备份脚本）。
    /// </summary>
    public static QuickSendReceiveContext? ArmQuickSend(ToSendData item)
    {
        if (item == null) return null;

        lock (Gate)
        {
            if (_active == null)
                _backupScript = NormalizeName(Global.setting.recvScript);

            var requested = NormalizeScriptName(item.recvScriptPath);
            if (requested == null)
            {
                RestoreLocked();
                return null;
            }

            var script = requested;
            var scriptFile = ResolveScriptFile(script);
            if (scriptFile == null || !File.Exists(scriptFile))
            {
                // 旧 UI：脚本文件不存在时清掉无效配置并回退到 default.lua。
                item.recvScriptPath = "";
                EnsureDefaultScript();
                script = DefaultScript;
            }

            Global.setting.recvScript = script;
            _active = new QuickSendReceiveContext(script);
            RestartRestoreTimerLocked();
            return _active;
        }
    }

    /// <summary>取当前激活的快捷发送接收上下文。</summary>
    public static bool TryGetActive(out QuickSendReceiveContext? context)
    {
        lock (Gate)
        {
            context = _active;
            return context != null;
        }
    }

    /// <summary>
    /// 恢复备份脚本（等价于旧 UI MainWindow.xaml.cs:845 SendUartData_Executed 的恢复）。
    /// 快捷发送的抑制范围内不恢复，避免同线程常规发送入口打断临时接收脚本。
    /// </summary>
    public static void Restore()
    {
        if (_suppressSendRestore) return;
        lock (Gate)
        {
            RestoreLocked();
        }
    }

    /// <summary>抑制本次快捷发送自身日志触发的"常规发送恢复"。</summary>
    public static IDisposable SuppressSendRestore() => new SuppressionScope();

    private static void RestoreLocked()
    {
        _active = null;
        if (_restoreTimer != null)
        {
            _restoreTimer.Dispose();
            _restoreTimer = null;
        }
        Global.setting.recvScript = _backupScript;
    }

    private static void RestartRestoreTimerLocked()
    {
        if (_restoreTimer == null)
            _restoreTimer = new Timer(_ => Restore(), null, Timeout.Infinite, Timeout.Infinite);
        _restoreTimer.Change(RestoreIdleTimeout, Timeout.InfiniteTimeSpan);
    }

    private static void HookLogger()
    {
        if (_hooked) return;
        _hooked = true;
        // 旧 UI 常规发送（MainWindow.SendUartData_Executed）无条件恢复备份脚本；
        // SendPage.Send() 已显式调用 Restore()，此处兜底覆盖其他直接触发 Logger.ShowData 的发送路径。
        Logger.DataShowTask += (_, e) =>
        {
            if (_suppressSendRestore) return;
            if (e is DataShowPara { send: true })
                Restore();
        };
    }

    private static string NormalizeName(string? name) =>
        NormalizeScriptName(name) ?? DefaultScript;

    /// <summary>
    /// 校验脚本名：只接受不含路径分隔符、父目录段及控制字符的脚本名（不含 .lua）。
    /// 防止 recvScriptPath 通过配置或 JSON 导入注入路径穿越。
    /// </summary>
    private static string? NormalizeScriptName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        if (trimmed.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        if (string.IsNullOrWhiteSpace(trimmed)) return null;
        if (trimmed is "." or "..") return null;
        if (trimmed.Contains("..", StringComparison.Ordinal)) return null;
        foreach (var c in trimmed)
        {
            if (char.IsControl(c) || c is '/' or '\\' or ':' or '\0' || Path.GetInvalidFileNameChars().Contains(c))
                return null;
        }
        return trimmed;
    }

    private static string? ResolveScriptFile(string name)
    {
        var baseDir = Path.GetFullPath(Path.Combine(Global.ProfilePath, ScriptPath))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = baseDir + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(prefix, name + ".lua"));
        if (!fullPath.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        return fullPath;
    }

    private static void EnsureDefaultScript()
    {
        try
        {
            var path = ResolveScriptFile(DefaultScript);
            if (path != null && !File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Create(path).Close();
            }
        }
        catch
        {
            // 脚本目录不可写时不应阻断发送。
        }
    }

    private sealed class SuppressionScope : IDisposable
    {
        private readonly bool _previous = _suppressSendRestore;
        public SuppressionScope() => _suppressSendRestore = true;
        public void Dispose() => _suppressSendRestore = _previous;
    }
}

/// <summary>一次快捷发送激活的接收脚本快照。</summary>
public sealed record QuickSendReceiveContext(string Script);
