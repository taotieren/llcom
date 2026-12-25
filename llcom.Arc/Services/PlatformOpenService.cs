using AwAUI.Platform;
using Llcom.Arc.Views;

namespace Llcom.Arc.Services;

/// <summary>
/// 跨平台外部 URL / 目录打开的统一入口。
/// 与直接 fire-and-forget 调用 Platform.Launcher 不同，本服务 await 平台返回的 Task&lt;bool&gt;，
/// 失败时把可复制的目标地址/目录与平台排障提示写入 DeviceState，避免无 xdg-open/portal 或沙箱拒绝时静默失败。
/// </summary>
public sealed class PlatformOpenService
{
    public static PlatformOpenService Shared { get; } = new(LaunchPlatformUriAsync, RevealPlatformFolderAsync);

    private readonly Func<Uri, CancellationToken, Task<bool>> _launchUri;
    private readonly Func<string, CancellationToken, Task<bool>> _revealFolder;

    public PlatformOpenService(
        Func<Uri, CancellationToken, Task<bool>> launchUri,
        Func<string, CancellationToken, Task<bool>> revealFolder)
    {
        _launchUri = launchUri ?? throw new ArgumentNullException(nameof(launchUri));
        _revealFolder = revealFolder ?? throw new ArgumentNullException(nameof(revealFolder));
    }

    public static Task<bool> OpenUrlAsync(string? url) =>
        Shared.OpenUrlAsync(url, CancellationToken.None);

    public static Task<bool> RevealFolderAsync(string? directory) =>
        Shared.RevealFolderAsync(directory, CancellationToken.None);

    /// <summary>URL scheme 白名单：仅允许 http/https，与视图原有校验保持一致。</summary>
    public static bool IsSafeHttpUrl(string? value, out string? url)
    {
        url = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrEmpty(uri.Host)) return false;
        url = trimmed;
        return true;
    }

    public async Task<bool> OpenUrlAsync(string? url, CancellationToken cancellationToken = default)
    {
        if (!IsSafeHttpUrl(url, out var safeUrl)) return false;
        try
        {
            var launched = await _launchUri(new Uri(safeUrl!), cancellationToken).ConfigureAwait(false);
            if (launched) return true;
            ReportFailure(
                string.Format(
                    ViewHelpers.L("ArcStatusOpenUrlFailed", "Open URL failed: {0}"),
                    BuildFailureDetail(safeUrl!, null)));
            return false;
        }
        catch (Exception ex)
        {
            ReportFailure(
                string.Format(
                    ViewHelpers.L("ArcStatusOpenUrlFailed", "Open URL failed: {0}"),
                    BuildFailureDetail(safeUrl!, ex.Message)));
            return false;
        }
    }

    public async Task<bool> RevealFolderAsync(string? directory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        var path = directory.Trim();
        try
        {
            if (!Directory.Exists(path))
            {
                ReportFailure(string.Format(
                    ViewHelpers.L("ArcStatusOpenScriptFolderFailed", "Open script folder failed: {0}"),
                    BuildFailureDetail(path, "directory does not exist")));
                return false;
            }
            var revealed = await _revealFolder(path, cancellationToken).ConfigureAwait(false);
            if (revealed) return true;
            ReportFailure(string.Format(
                ViewHelpers.L("ArcStatusOpenScriptFolderFailed", "Open script folder failed: {0}"),
                BuildFailureDetail(path, null)));
            return false;
        }
        catch (Exception ex)
        {
            ReportFailure(string.Format(
                ViewHelpers.L("ArcStatusOpenScriptFolderFailed", "Open script folder failed: {0}"),
                BuildFailureDetail(path, ex.Message)));
            return false;
        }
    }

    /// <summary>生成包含可复制目标与平台排障提示的失败详情。</summary>
    public static string BuildFailureDetail(string target, string? reason)
    {
        var hint = OperatingSystem.IsLinux()
            ? "install xdg-utils (xdg-open) or a freedesktop portal"
            : OperatingSystem.IsMacOS()
                ? "allow external URL / Finder access in macOS sandbox settings"
                : "check the default browser / file association";
        var detail = $"{target} ({hint})";
        return string.IsNullOrWhiteSpace(reason) ? detail : $"{reason}; {detail}";
    }

    private static void ReportFailure(string message)
    {
        try { DeviceState.Shared.Add(message); }
        catch { }
    }

    private static Task<bool> LaunchPlatformUriAsync(Uri uri, CancellationToken cancellationToken) =>
        PlatformServices.Detached.Launcher.LaunchUriAsync(uri, cancellationToken);

    private static Task<bool> RevealPlatformFolderAsync(string directory, CancellationToken cancellationToken) =>
        PlatformServices.Detached.Launcher.RevealAsync(directory, cancellationToken);
}
