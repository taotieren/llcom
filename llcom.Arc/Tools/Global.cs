using System.Diagnostics;
using System.Globalization;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Services;

namespace Llcom.Arc.Tools;

/// <summary>
/// 跨平台全局状态。只保留核心模块需要的平台无关能力。
/// </summary>
public static class Global
{
    static Global()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 对齐旧 llcom/Tools/Global.cs:170-172：启动重置计数与“停止打印”。
        setting.SentCount = 0;
        setting.ReceivedCount = 0;
        setting.DisableLog = false;
    }

    public static event EventHandler? ProgramClosedEvent;
    public static event EventHandler? RefreshLuaScriptListEvent;

    public static string apiDocumentUrl = "https://github.com/chenxuuu/llcom/blob/master/LuaApi.md";

    private static bool _isMainWindowsClosed;
    public static bool isMainWindowsClosed
    {
        get => _isMainWindowsClosed;
        set
        {
            _isMainWindowsClosed = value;
            if (!value) return;

            try { uart.WaitUartReceive.Set(); } catch { }
            ReleaseSingleInstanceLock();
            ProgramClosedEvent?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>已签名代码根目录，始终等于 AppContext.BaseDirectory；ProfilePath 与单实例锁仍基于此目录判定。</summary>
    public static string AppPath { get; } =
        (AppContext.BaseDirectory ?? Directory.GetCurrentDirectory())
        .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static string _contentRoot = ResolveContentRoot(AppPath);

    /// <summary>只读资源根目录：默认为 AppPath；macOS .app bundle 内指向 &lt;Bundle&gt;/Contents/Resources/。</summary>
    public static string ContentRoot => _contentRoot;

    /// <summary>
    /// 纯路径解析：当 appPath 位于 &lt;Bundle&gt;/Contents/MacOS/ 时，将只读资源根解析为
    /// &lt;Bundle&gt;/Contents/Resources/；其它平台与便携部署保持与 AppPath 一致。
    /// 不写盘、不做写探针，保证便携目录与只读安装目录语义不变。
    /// </summary>
    public static string ResolveContentRoot(string appPath)
    {
        var full = Path.GetFullPath(appPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var segments = full.Split(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 3
            && string.Equals(segments[^2], "Contents", StringComparison.Ordinal)
            && string.Equals(segments[^1], "MacOS", StringComparison.Ordinal))
        {
            var contents = Path.GetDirectoryName(full) ?? full;
            return Path.GetFullPath(Path.Combine(contents, "Resources")) + Path.DirectorySeparatorChar;
        }
        return full + Path.DirectorySeparatorChar;
    }

    // 系统安装前缀不做写探针（避免 root 或签名 .app 包内容被探测文件短暂改动）；
    // Resolve 会在 Unix root/系统前缀且未显式指定 LLCOM_PROFILE_PATH 时回退用户数据目录。
    public static string ProfilePath { get; } = ProfilePathResolver.Resolve(
        AppPath,
        Environment.GetEnvironmentVariable(ProfilePathResolver.ProfilePathEnvironmentVariable),
        ProfilePathResolver.GetUserDataRoot(),
        !ProfilePathResolver.IsSystemInstallPath(AppPath) && ProfilePathResolver.CanWriteToDirectory(AppPath));

    public static Settings setting { get; } = LoadSettings();

    private static Settings LoadSettings()
    {
        ProfileInitializer.EnsureInitialized(AppPath, ProfilePath, ContentRoot);
        return Settings.Load();
    }

    public static Uart uart { get; } = new();

    public static bool HasNewVersion { get; set; }

    public static string LockFilePath => Path.Combine(ProfilePath, "lock");

    /// <summary>
    /// 从 lock 文件内容解析持有者 PID；兼容旧版空 lock 文件（返回 null）。
    /// </summary>
    public static int? TryParseLockPid(string? lockContent)
    {
        if (string.IsNullOrWhiteSpace(lockContent)) return null;
        return int.TryParse(lockContent.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0
            ? pid
            : null;
    }

    /// <summary>
    /// 纯逻辑判定：lock 是否由另一个存活实例持有。
    /// 新版 lock 记录 PID，存活及身份由 isProcessAlive 判定；
    /// 旧版空 lock 退化为同名进程数量 &gt; 1（与旧 UI 的 Process.GetProcessesByName 判定一致）。
    /// </summary>
    public static bool IsLockHeldByAnotherInstance(
        string? lockContent,
        int currentProcessId,
        Func<int, bool> isProcessAlive,
        int sameNameProcessCount)
    {
        var pid = TryParseLockPid(lockContent);
        if (pid.HasValue)
            return pid.Value != currentProcessId && isProcessAlive(pid.Value);
        return sameNameProcessCount > 1;
    }

    private static int CountSameNameProcesses()
    {
        try
        {
            var name = Process.GetCurrentProcess().ProcessName;
            return Process.GetProcessesByName(name).Length;
        }
        catch { return 0; }
    }

    private static bool IsOwnAppProcess(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var candidate = Process.GetProcessById(pid);
            using var current = Process.GetCurrentProcess();
            if (!string.Equals(candidate.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase))
                return false;

            var candidatePath = TryGetExecutablePath(candidate);
            var currentPath = TryGetExecutablePath(current);
            return string.IsNullOrEmpty(candidatePath) || string.IsNullOrEmpty(currentPath)
                || string.Equals(candidatePath, currentPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static string? TryGetExecutablePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch { return null; }
    }

    /// <summary>
    /// 跨平台单实例锁：在 ProfilePath 原子创建 lock 并写入当前 PID，对齐旧 UI 的同目录单开策略。
    /// </summary>
    public static bool TryAcquireSingleInstanceLock() => TryAcquireSingleInstanceLock(out _);

    public static bool TryAcquireSingleInstanceLock(out string? error) => TryAcquireLockAt(LockFilePath, out error);

    /// <summary>
    /// 返回 false 表示已有另一个存活实例，或配置目录不可写；调用方应提示并退出，避免争抢串口和 settings.json。
    /// </summary>
    public static bool TryAcquireLockAt(string lockPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(lockPath))
        {
            error = "单实例锁路径为空";
            return false;
        }

        var directory = Path.GetDirectoryName(lockPath);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using var stream = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                var bytes = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                stream.Write(bytes, 0, bytes.Length);
                return true;
            }
            catch (IOException)
            {
                if (!File.Exists(lockPath))
                {
                    if (Directory.Exists(lockPath))
                    {
                        error = $"单实例锁路径已被目录占用：{lockPath}";
                        return false;
                    }
                    if (!string.IsNullOrEmpty(directory)
                        && (!Directory.Exists(directory) || !ProfilePathResolver.CanWriteToDirectory(directory)))
                    {
                        error = $"无法创建或写入用户配置目录：{directory}";
                        return false;
                    }
                    continue;
                }

                string content;
                try
                {
                    content = File.ReadAllText(lockPath);
                }
                catch { continue; }

                if (IsLockHeldByAnotherInstance(content, Environment.ProcessId, IsOwnAppProcess, CountSameNameProcesses()))
                    return false;

                // 陈旧 lock（进程已退出或 PID 复用），清理后重试；删除失败必须明确报错，
                // 否则 Windows 上文件被占用时会伪装成功并允许并发启动多个实例。
                try { File.Delete(lockPath); }
                catch (Exception ex)
                {
                    error = $"无法删除陈旧的单实例锁文件：{lockPath}（{ex.Message}）；请关闭占用该文件的程序，或设置 {ProfilePathResolver.ProfilePathEnvironmentVariable} 指向可写目录";
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                error = $"无法写入单实例锁或用户配置目录：{lockPath}（请检查目录权限，或设置 {ProfilePathResolver.ProfilePathEnvironmentVariable} 指向可写目录）";
                return false;
            }
        }
        error = $"无法获取单实例锁：{lockPath}（多次重试后仍被占用，请关闭其它实例，或设置 {ProfilePathResolver.ProfilePathEnvironmentVariable} 指向可写目录）";
        return false;
    }

    /// <summary>
    /// 仅清理属于本进程（或旧版无 PID）的 lock，避免误删其它实例的锁。
    /// </summary>
    public static void ReleaseSingleInstanceLock()
    {
        try
        {
            var lockPath = LockFilePath;
            if (!File.Exists(lockPath)) return;
            var pid = TryParseLockPid(File.ReadAllText(lockPath));
            if (pid.HasValue && pid.Value != Environment.ProcessId) return;
            File.Delete(lockPath);
        }
        catch { }
    }

    public static void RefreshLuaScriptList() => RefreshLuaScriptListEvent?.Invoke(null, EventArgs.Empty);

    public static Encoding GetEncoding()
    {
        try { return Encoding.GetEncoding(setting.encoding); }
        catch { return Encoding.UTF8; }
    }

    public static string Byte2Hex(byte[] data, string separator = "", int length = -1)
    {
        if (data == null) return "";
        if (length < 0) length = data.Length;
        return BitConverter.ToString(data, 0, Math.Min(length, data.Length)).Replace("-", separator);
    }

    public static byte[] Hex2Byte(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Array.Empty<byte>();
        var cleaned = new string(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length % 2 != 0) cleaned = "0" + cleaned;
        var result = new byte[cleaned.Length / 2];
        for (var i = 0; i < result.Length; i++)
            byte.TryParse(cleaned.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result[i]);
        return result;
    }

    /// <summary>
    /// 解析 ContentRoot 下的只读资源相对路径：拒绝 ..、绝对路径、NUL 与盘符，
    /// 并用 GetFullPath + 前缀边界校验确保解析结果位于 ContentRoot 内。
    /// </summary>
    private static bool TryResolveAssetPath(string? relativePath, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var text = relativePath.Trim();
        if (text.Contains("..", StringComparison.Ordinal)
            || text.Contains('\0')
            || text.Contains(':')
            || Path.IsPathRooted(text))
            return false;

        var sep = Path.DirectorySeparatorChar;
        var normalized = text.Replace('/', sep).Replace('\\', sep);
        if (Path.IsPathRooted(normalized)) return false;

        var root = Path.GetFullPath(ContentRoot);
        var prefix = root.EndsWith(sep) ? root : root + sep;
        var candidate = Path.GetFullPath(Path.Combine(root, normalized));
        if (!candidate.StartsWith(prefix, StringComparison.Ordinal)) return false;
        fullPath = candidate;
        return true;
    }

    public static byte[] GetAssetsFileContent(string relativePath)
    {
        if (!TryResolveAssetPath(relativePath, out var path)) return Array.Empty<byte>();
        return File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
    }

    public static string? LoadLanguageFile(string languagefileName)
    {
        var path = Path.Combine(ContentRoot, "Languages", $"{languagefileName}.json");
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }
}
