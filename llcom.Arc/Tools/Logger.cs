using System.Globalization;
using System.Text;
using Llcom.Arc.Models;

namespace Llcom.Arc.Tools;

public class DataShow
{
    public DateTime time { get; set; } = DateTime.Now;
    public byte[] data { get; set; } = Array.Empty<byte>();
}

public sealed class DataShowPara : DataShow
{
    public bool send { get; set; }
}

public sealed class DataShowRaw : DataShow
{
    public string title { get; set; } = "";
    public string color { get; set; } = "";
}

/// <summary>
/// 跨平台日志与数据展示事件，语义对齐当前主项目 llcom/Tools/Logger.cs。
/// </summary>
public static class Logger
{
    /// <summary>跨平台日志目录名，对齐旧 UI SettingWindow.xaml.cs:352 的 "logs"。</summary>
    public const string LogDirectoryName = "logs";

    /// <summary>Lua 日志归档目录，对齐旧 UI llcom/Tools/Logger.cs:115 的 user_script_run/logs。</summary>
    public const string LuaLogDirectoryName = "user_script_run/logs";

    /// <summary>按天/按大小轮转后的文件保留上限，对齐旧 UI 的 retainedFileCountLimit: 30。</summary>
    private const int RetainedFileCountLimit = 30;

    /// <summary>当前活动日志文件大小上限，超过即轮转为 logYYYYMMDD[_NNN].txt（无需 Serilog）。</summary>
    private const long MaxActiveFileBytes = 20L * 1024 * 1024;

    private static readonly object UartLock = new();
    private static readonly object LuaLock = new();

    public static event EventHandler<DataShow>? DataShowTask;
    public static event EventHandler? DataClearEvent;

    public static void ClearData() => DataClearEvent?.Invoke(null, EventArgs.Empty);

    public static void ShowData(byte[] data, bool send)
    {
        if (Global.setting.DisableLog) return;
        DataShowTask?.Invoke(null, new DataShowPara { data = data, send = send });
    }

    public static void ShowRawData(string title, byte[] data, bool send) =>
        ShowDataRaw(new DataShowRaw { title = title, data = data, color = send ? "red" : "green" });

    public static void ShowDataRaw(DataShowRaw item)
    {
        if (Global.setting.DisableLog) return;
        DataShowTask?.Invoke(null, item);
    }

    public static void AddUartLogInfo(string text) =>
        Append(UartLock, "uart.log", "INF", Path.Combine(Global.ProfilePath, LogDirectoryName), text);

    public static void AddUartLogDebug(string text) =>
        Append(UartLock, "uart.log", "DBG", Path.Combine(Global.ProfilePath, LogDirectoryName), text);

    public static void AddLuaLog(string text) =>
        Append(LuaLock, "lua.log", "INF", Path.Combine(Global.ProfilePath, LuaLogDirectoryName), text);

    /// <summary>返回指定日志文件与 Append 共用的静态锁，供清空入口加锁以与追加/轮转互斥。</summary>
    public static object GetLogSyncRoot(string fileName) =>
        string.Equals(fileName, "lua.log", StringComparison.OrdinalIgnoreCase) ? LuaLock : UartLock;

    /// <summary>在共享锁内清空单个日志文件，避免与并发 Append/RotateIfNeeded 冲突。</summary>
    public static void ClearLogFile(string path)
    {
        try
        {
            lock (GetLogSyncRoot(Path.GetFileName(path)))
            {
                // FileShare.ReadWrite 与 LogReader 的读取共享模式一致，避免 Windows 双向共享检查下互相 IOException。
                if (File.Exists(path))
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    stream.SetLength(0);
                }
            }
        }
        catch
        {
            // 日志失败不能影响设备通信。
        }
    }

    private static void Append(object sync, string fileName, string level, string archiveDir, string message)
    {
        // 对齐旧 llcom/Tools/Logger.cs:27,39,52：DisableLog 只拦截界面打印，文件日志照常写入。
        try
        {
            var dir = Path.Combine(Global.ProfilePath, LogDirectoryName);
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(archiveDir);
            var path = Path.Combine(dir, fileName);
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
            lock (sync)
            {
                RotateIfNeeded(path, archiveDir);
                // 默认追加 API 使用 FileShare.Read，在 Windows 上与 LogReader 的并发读取互相冲突；
                // 使用 FileShare.ReadWrite 追加，与读取端共享模式保持一致。
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.Write(line);
            }
        }
        catch
        {
            // 日志失败不能影响设备通信。
        }
    }

    private static void RotateIfNeeded(string activePath, string archiveDir)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(activePath);
            if (!info.Exists || info.Length == 0) return;
        }
        catch { return; }

        var lastWrite = info.LastWriteTime;
        var dayChanged = lastWrite.Date != DateTime.Today;
        if (!dayChanged && info.Length < MaxActiveFileBytes) return;

        var stamp = (dayChanged ? lastWrite : DateTime.Now)
            .ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        for (var suffix = 0; suffix < 1000; suffix++)
        {
            var name = suffix == 0 ? $"log{stamp}.txt" : $"log{stamp}_{suffix:D3}.txt";
            var target = Path.Combine(archiveDir, name);
            try
            {
                File.Move(activePath, target, overwrite: false);
                PruneArchives(archiveDir);
                return;
            }
            catch (IOException) when (File.Exists(target)) { continue; }
            catch { return; }
        }
    }

    private static void PruneArchives(string archiveDir)
    {
        try
        {
            var expired = Directory.EnumerateFiles(archiveDir, "log*.txt", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(RetainedFileCountLimit);
            foreach (var file in expired)
            {
                try { file.Delete(); } catch { }
            }
        }
        catch { }
    }
}
