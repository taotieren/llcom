using System.Reflection;
using System.Xml;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class AboutPage : Component
{
    private const int OverallTimeoutSeconds = 120;

    private readonly PageAsyncLoadGuard _updateGuard = new();
    private CancellationTokenSource? _updateCts;
    private string _updateStatus = "";
    private string? _downloadUrl;
    private bool _updateAvailable;

    protected override void OnMount()
    {
        // 对齐旧 UI AboutPage.xaml.cs:29-41,45-72：无论 autoUpdate 是否开启都检查更新源；
        // autoUpdate=false 时仅提示发现新版本（不自动下载/安装），true 时行为不变。
        // llcom.Arc 跨平台运行，只做版本提示，不自动下载/安装 Windows 便携包。
        if (!_updateGuard.TryStartInitial()) return;
        StartCheck();
    }

    protected override void OnUnmount()
    {
        _updateGuard.CancelPending();
        CancelInFlightCheck();
    }

    private void StartCheck()
    {
        CancelInFlightCheck();
        var cts = new CancellationTokenSource();
        _updateCts = cts;
        _ = CheckUpdateAsync(_updateGuard.Generation, cts);
    }

    private void CancelInFlightCheck()
    {
        var cts = _updateCts;
        _updateCts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    protected override Node Build()
    {
        var info = ViewHelpers.Column(8);
        info.Children!.Add(new Span(ViewHelpers.L("AboutSubTitle", "Debug serial port with Lua scripts"))
        {
            Style = "font-size:18px; font-weight:600;",
        });
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutDiscriptionMain", "LLCOM is a reliable serial debugging tool with auto reconnect and quick send area.")));
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutDiscriptionMore", "It also includes a Lua runtime for automation.")));
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutDevelopers", "Developers: chenxuuu, whc2001")));
        // 对齐旧 UI AboutPage.xaml:41-46,58-75 与 AboutPage.xaml.cs:36：QQ 群、译者、致谢项目与实际程序集版本。
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutQQGroup", "QQ group: 931546484")));
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutTranslator", "translators: chenxuuu")));
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutThanksProjects", "Thanks these projects:")));
        info.Children!.Add(ViewHelpers.Text("xLua / AdonisUI / AvalonEdit / LibUsbDotNet / Costura.Fody"));
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";
        info.Children!.Add(ViewHelpers.Text($"{ViewHelpers.L("AboutVersion", "Version")}: {version}"));
        info.Children!.Add(ViewHelpers.Text(PlatformInfo.RuntimeDescription));
        info.Children!.Add(ViewHelpers.Text(Global.ProfilePath));

        // 对齐旧 UI AboutPage.xaml:35-36：autoUpdate 开关与检查更新按钮。
        var autoUpdate = new CheckBox { DefaultIsChecked = Global.setting.autoUpdate };
        autoUpdate.IsCheckedChanged = value =>
        {
            Global.setting.autoUpdate = value ?? false;
            Global.setting.Save();
            Invalidate();
        };
        // 标签放进 CheckBox.Children（AwAUI 渲染为 label part），点文字与点小方块等价；
        // 标签留在外面时只有小方块可点，点文字不会切换开关。
        autoUpdate.Children = new NodeList { new Span(ViewHelpers.L("AboutAutoUpdate", "Auto update")) };
        info.Children!.Add(autoUpdate);

        var checkButton = ViewHelpers.ActionButton(
            ViewHelpers.L("AboutCheckUpdate", "Check for updates"),
            () =>
            {
                if (!_updateGuard.TryStart()) return;
                StartCheck();
            },
            ButtonVariant.Primary);
        info.Children!.Add(checkButton);

        var status = _updateGuard.IsLoading
            ? ViewHelpers.L("AboutLoadingUpdate", "Checking update...")
            : !string.IsNullOrWhiteSpace(_updateStatus)
                ? _updateStatus
                : Global.setting.autoUpdate
                    ? ""
                    : ViewHelpers.L("AboutAutoUpdateDisabled", "Auto update is disabled");
        if (!string.IsNullOrWhiteSpace(status))
            info.Children!.Add(new Span(status)
            {
                Style = "font-size:12px; color:var(--arc-text-secondary);",
            });

        // 更新提示保留全平台；"Download update" 指向 Windows 便携包，仅在 Windows 展示，
        // 避免 Linux/macOS 上出现指向错误产物的假按钮。
        if (OperatingSystem.IsWindows() && _updateAvailable && !string.IsNullOrWhiteSpace(_downloadUrl))
            info.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("AboutDownloadUpdate", "Download update"),
                () => OpenUrl(_downloadUrl),
                ButtonVariant.Secondary));

        // 对齐旧 UI AboutPage.xaml:48-55：在 GitHub/反馈按钮上方按旧顺序展示说明文案。
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutGitHubText", "Open-source project, welcome to star")));
        info.Children!.Add(ViewHelpers.Text(ViewHelpers.L("AboutFeedBack", "For feedback, please click the button below")));

        var actions = ViewHelpers.Row();
        // 对齐旧 UI AboutPage.xaml.cs:117-120：官网 https://llcom.papapoi.com/，经安全 URL 校验后展示。
        const string officialSite = "https://llcom.papapoi.com/";
        if (AutoUpdateFeed.TryGetSafeHttpUrl(officialSite, out var safeOfficialSite))
        {
            info.Children!.Add(ViewHelpers.Text(safeOfficialSite!));
            actions.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("AboutOfficialSite", "Official website"),
                () => OpenUrl(safeOfficialSite),
                ButtonVariant.Secondary));
        }
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("AboutGitHubButton", "Open GitHub"), () =>
        {
            OpenUrl("https://github.com/chenxuuu/llcom");
        }, ButtonVariant.Primary));
        // 对齐旧 UI AboutPage.xaml.cs:107-110：反馈直达新建 issue 选择页，而非 issues 列表。
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("AboutFeedBackButton", "Feedback"), () =>
        {
            OpenUrl("https://github.com/chenxuuu/llcom/issues/new/choose");
        }, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaApiReference", "Lua API"), () =>
        {
            OpenUrl(Global.apiDocumentUrl);
        }, ButtonVariant.Ghost));
        info.Children!.Add(actions);

        return ViewHelpers.Section(ViewHelpers.L("AboutCard", "About"), ViewHelpers.L("AboutSubTitle", "Debug serial port with Lua scripts"), info, ArcIcons.Info);
    }

    private void OpenUrl(string? url)
    {
        if (!AutoUpdateFeed.TryGetSafeHttpUrl(url, out var safeUrl)) return;
        // PlatformOpenService 内部 await 平台 Task<bool>，失败时把可复制 URL 与排障提示写入 DeviceState。
        _ = PlatformOpenService.OpenUrlAsync(safeUrl);
    }

    private bool IsCurrent(int generation) => _updateGuard.IsCurrent(generation) && IsMounted;

    private async Task CheckUpdateAsync(int generation, CancellationTokenSource cts)
    {
        _updateStatus = "";
        _updateAvailable = false;
        _downloadUrl = null;
        if (IsCurrent(generation)) Invalidate();

        using var scope = cts;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(OverallTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(scope.Token, timeout.Token);
        var cancelToken = linked.Token;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var xml = await LimitedHttpRead.GetStringAsync(
                client, AutoUpdateFeed.BuildFeedUrl(), cancelToken, "llcom").ConfigureAwait(false);
            if (!AutoUpdateFeed.TryParse(xml, out var remoteVersion, out var downloadUrl, out _))
            {
                if (!IsCurrent(generation)) return;
                _updateStatus = ViewHelpers.L("AboutUpdateInvalid", "Update check failed: invalid update feed");
                return;
            }

            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);
            var newer = AutoUpdateFeed.IsNewer(remoteVersion!, currentVersion);
            if (!IsCurrent(generation)) return;

            Global.HasNewVersion = newer;
            _updateAvailable = newer;
            _downloadUrl = newer ? downloadUrl : null;
            _updateStatus = newer
                ? $"{ViewHelpers.L("AboutUpdateAvailable", "New version available")}: {remoteVersion} {string.Format(ViewHelpers.L("ArcAboutCurrentVersion", "(current {0})"), currentVersion)}"
                : $"{ViewHelpers.L("AboutUpToDate", "Up to date")}: {currentVersion}";
        }
        catch (Exception ex)
        {
            if (!IsCurrent(generation)) return;
            var reason = timeout.IsCancellationRequested
                ? $"timed out after {OverallTimeoutSeconds}s"
                : ex.Message;
            _updateStatus = $"{ViewHelpers.L("AboutUpdateCheckFailed", "Update check failed, please check your network")}: {reason}";
        }
        finally
        {
            _updateGuard.TryFinish(generation);
            if (ReferenceEquals(_updateCts, cts)) _updateCts = null;
            // 所有早退路径（含 TryParse 失败）也必须刷新界面，否则会一直留在 "Checking update..."。
            if (IsCurrent(generation)) Invalidate();
        }
    }
}

/// <summary>
/// 旧 UI 的 AutoUpdater.NET 更新源解析（https://llcom.papapoi.com/autoUpdate.xml）。
/// 纯逻辑，供页面与单元测试复用；不下载、不执行任何更新包。
/// </summary>
public static class AutoUpdateFeed
{
    public const string FeedUrl = "https://llcom.papapoi.com/autoUpdate.xml";

    public static string BuildFeedUrl() => $"{FeedUrl}?{Random.Shared.Next()}";

    public static bool TryParse(
        string? xml,
        out Version? version,
        out string? downloadUrl,
        out string? changelogUrl)
    {
        version = null;
        downloadUrl = null;
        changelogUrl = null;
        if (string.IsNullOrWhiteSpace(xml)) return false;

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CloseInput = true,
            };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var document = System.Xml.Linq.XDocument.Load(reader);
            var root = document.Root;
            if (root is null || !string.Equals(root.Name.LocalName, "item", StringComparison.Ordinal))
                return false;

            var versionText = ChildValue(root, "version");
            if (versionText is null || !Version.TryParse(versionText, out var parsed))
                return false;

            version = parsed;
            TryGetSafeHttpUrl(ChildValue(root, "url"), out downloadUrl);
            TryGetSafeHttpUrl(ChildValue(root, "changelog"), out changelogUrl);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    public static bool IsNewer(Version remote, Version current) => remote > current;

    public static bool TryGetSafeHttpUrl(string? value, out string? url)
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

    private static string? ChildValue(System.Xml.Linq.XElement root, string localName)
    {
        foreach (var element in root.Elements())
            if (string.Equals(element.Name.LocalName, localName, StringComparison.Ordinal))
                return element.Value.Trim();
        return null;
    }
}
