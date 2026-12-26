using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Views;

/// <summary>
/// 在线脚本列表与详情页，语义来自旧 UI OnlineScriptsPage.xaml / .xaml.cs。
/// 列表卡片点击进入详情；详情展示作者、版本、Description/Note、脚本正文与源 URL，
/// 可返回列表、打开源 URL，下载时输入本地文件名且重名要求换名。
/// </summary>
public sealed class OnlineScriptsPage : Component
{
    private const int OverallTimeoutSeconds = 120;

    private readonly List<OnlineScript> _scripts = new();
    private readonly PageAsyncLoadGuard _loadGuard = new();
    private CancellationTokenSource? _loadCts;
    private string _status = "";
    // 对齐旧 UI OnlineScriptsPage.xaml:213-228 的加载进度条：真实分页进度，非假动画。
    private volatile int _progress;
    private volatile int _pagesLoaded;
    private volatile bool _progressIndeterminate = true;
    private bool _isInList = true;
    private OnlineScript? _scriptNow;
    private bool _downloadVisible;
    private string _downloadName = "";
    private string _downloadNotice = "";
    // 外部 URL 打开失败等页面级反馈：PlatformOpenService 只写 DeviceState，本页不渲染通用状态条，
    // 因此需要把失败结果显式呈现给当前页面，避免静默失败。
    private string _notice = "";

    protected override void OnMount()
    {
        // 对齐旧 UI OnlineScriptsPage.xaml.cs:79-93：打开页面时自动拉取一次脚本列表。
        // _loadGuard 保证同一组件只触发一次初始加载，卸载后丢弃在途回调。
        if (!_loadGuard.TryStartInitial()) return;
        StartLoad();
    }

    protected override void OnUnmount()
    {
        _loadGuard.CancelPending();
        CancelInFlightLoad();
    }

    private void StartLoad()
    {
        CancelInFlightLoad();
        // 对齐旧 UI OnlineScriptsPage.xaml.cs:56-59 RefreshList：刷新开始即清空旧列表，
        // 避免加载期间仍展示并可点击过期脚本卡片。
        _scripts.Clear();
        _notice = "";
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _ = LoadAsync(_loadGuard.Generation, cts);
    }

    private void CancelInFlightLoad()
    {
        var cts = _loadCts;
        _loadCts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    protected override Node Build() =>
        !_isInList && _scriptNow is not null ? BuildDetail(_scriptNow) : BuildList();

    private Node BuildList()
    {
        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.IconButton(
            ViewHelpers.L("ArcRefresh", "Refresh"), ArcIcons.RefreshCw,
            () =>
            {
                if (!_loadGuard.TryStart()) return;
                _status = ViewHelpers.L("OnlineScriptLoading", "Loading online scripts...");
                Invalidate();
                StartLoad();
            },
            ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.IconButton(
            ViewHelpers.L("OnlineScriptInfo", "Script submissions"), ArcIcons.Info,
            () => OpenUrl("https://github.com/chenxuuu/llcom/discussions/87"),
            ButtonVariant.Ghost));

        var list = ViewHelpers.Column(6);
        foreach (var script in _scripts)
            list.Children!.Add(BuildScriptCard(script));
        if (_scripts.Count == 0)
            list.Children!.Add(ViewHelpers.Text(string.IsNullOrWhiteSpace(_status)
                ? ViewHelpers.L("OnlineScriptLoading", "Loading online scripts...")
                : ViewHelpers.StatusText(_status)));

        // 加载到的脚本全部渲染；数量较多时用滚动容器浏览，不静默隐藏。
        var scroller = new ScrollViewer
        {
            Children = new NodeList(),
            Style = "flex:1; min-height:0; max-height:720px; overflow:auto;",
        };
        scroller.Children!.Add(list);

        var body = ViewHelpers.Column(10);
        body.Children!.Add(actions);
        if (!string.IsNullOrWhiteSpace(_notice))
            body.Children!.Add(BuildNotice(_notice));
        if (!_loadGuard.IsLoading && _scripts.Count > 0 && !string.IsNullOrWhiteSpace(_status))
            body.Children!.Add(new Span(ViewHelpers.StatusText(_status))
            {
                Style = "font-size:12px; color:var(--arc-text-secondary);",
            });
        if (_loadGuard.IsLoading)
        {
            var loading = ViewHelpers.Column(4);
            loading.Children!.Add(new Span(ViewHelpers.StatusText(_status))
            {
                Style = "font-size:12px; color:var(--arc-text-secondary);",
            });
            loading.Children!.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = _progress,
                IsIndeterminate = _progressIndeterminate,
                ShowProgressText = !_progressIndeterminate,
            });
            body.Children!.Add(loading);
        }
        body.Children!.Add(scroller);
        return ViewHelpers.Section(
            ViewHelpers.L("OnlineScriptTitle", "Community scripts"),
            ViewHelpers.L("OnlineScriptTitle", "Scripts shared by the llcom community"),
            body, ArcIcons.Globe);
    }

    private ArcButton BuildScriptCard(OnlineScript script)
    {
        var card = new ArcButton
        {
            Children = new NodeList(),
            Variant = ButtonVariant.Ghost,
            OnClick = _ => OpenDetail(script),
        };
        var content = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; flex-direction:column; align-items:stretch; gap:4px; width:100%; padding:10px; text-align:left; border:1px solid var(--arc-border); border-radius:8px;",
        };
        var header = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; justify-content:space-between; gap:8px;",
        };
        header.Children!.Add(new Span(script.Name) { Style = "font-weight:600;" });
        header.Children!.Add(new Span($"v{script.Version}") { Style = "font-size:12px; color:var(--arc-text-secondary);" });
        content.Children!.Add(header);
        content.Children!.Add(new Span(script.Description ?? "")
        {
            Style = "font-size:12px; color:var(--arc-text-secondary);",
        });
        content.Children!.Add(new Span(script.Author ?? "")
        {
            Style = "font-size:11px; color:var(--arc-text-muted);",
        });
        card.Children!.Add(content);
        return card;
    }

    private Node BuildDetail(OnlineScript script)
    {
        var top = ViewHelpers.Row();
        top.Children!.Add(ViewHelpers.IconButton(
            ViewHelpers.L("ArcBack", "Back"), ArcIcons.ArrowLeft, BackToList, ButtonVariant.Ghost));
        if (!string.IsNullOrWhiteSpace(script.Url))
            top.Children!.Add(ViewHelpers.IconButton(
                ViewHelpers.L("OnlineScriptOpenUrl", "Open source URL"), ArcIcons.ExternalLink,
                () => OpenUrl(script.Url), ButtonVariant.Ghost));

        var meta = ViewHelpers.Row(14);
        meta.Children!.Add(new Span($"{ViewHelpers.L("OnlineScriptAuthor", "Author:")} {script.Author}")
        {
            Style = "font-size:12px;",
        });
        meta.Children!.Add(new Span($"{ViewHelpers.L("OnlineScriptVersion", "Version:")} {script.Version}")
        {
            Style = "font-size:12px;",
        });

        var body = ViewHelpers.Column(10);
        body.Children!.Add(top);
        body.Children!.Add(meta);

        ViewHelpers.AddLabeled(body, ViewHelpers.L("OnlineScriptDescription", "Description:"),
            WrapText(script.Description ?? ""));
        ViewHelpers.AddLabeled(body, ViewHelpers.L("OnlineScriptNote", "Note:"),
            WrapText(script.Note ?? ""));
        if (!string.IsNullOrWhiteSpace(script.Url))
        {
            ViewHelpers.AddLabeled(body, ViewHelpers.L("OnlineScriptUrl", "Source URL:"),
                ViewHelpers.ActionButton(script.Url!, () => OpenUrl(script.Url), ButtonVariant.Ghost));
        }

        var source = new TextBox
        {
            Text = script.Script ?? "",
            AcceptsReturn = true,
            IsReadOnly = true,
            Style = "height:260px; --aw-textarea-height:260px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace; font-size:12px;",
        };
        body.Children!.Add(source);

        body.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("OnlineScriptDownload", "Download this script"),
            () => BeginDownload(script),
            ButtonVariant.Primary));

        if (_downloadVisible)
        {
            var downloadBox = new TextBox
            {
                Text = _downloadName,
                Watermark = ViewHelpers.L("OnlineScriptDownloadSaveNotice", "Please input a file name:"),
                Style = "flex:1; min-width:0; width:100%;",
            };
            downloadBox.TextChanged = text => _downloadName = text;

            var downloadActions = ViewHelpers.Row(8);
            downloadActions.Children!.Add(new Span(
                ViewHelpers.L("OnlineScriptDownloadSaveNotice", "Please input a file name:"))
            {
                Style = "font-size:12px;",
            });
            downloadActions.Children!.Add(downloadBox);
            downloadActions.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("InputDialogConfirm", "OK"),
                () => ConfirmDownload(script),
                ButtonVariant.Primary));
            downloadActions.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("InputDialogCancel", "Cancel"),
                () =>
                {
                    _downloadVisible = false;
                    _downloadNotice = "";
                    Invalidate();
                },
                ButtonVariant.Ghost));
            downloadActions.Style = "flex-wrap:wrap; align-items:center;";
            body.Children!.Add(downloadActions);
        }

        if (!string.IsNullOrWhiteSpace(_notice))
            body.Children!.Add(BuildNotice(_notice));
        if (!string.IsNullOrWhiteSpace(_downloadNotice))
            body.Children!.Add(BuildNotice(_downloadNotice));

        return ViewHelpers.Section(
            script.Name,
            ViewHelpers.L("OnlineScriptDetails", "Online script details"),
            body, ArcIcons.FileCode);
    }

    private static Span BuildNotice(string text) => new(text)
    {
        Style = "font-size:12px; color:var(--arc-warning);",
    };

    private static Span WrapText(string text) => new(text)
    {
        Style = "white-space:pre-wrap; word-break:break-word;",
    };

    private void OpenDetail(OnlineScript script)
    {
        _scriptNow = script.Copy();
        _isInList = false;
        _downloadVisible = false;
        _downloadNotice = "";
        _notice = "";
        Invalidate();
    }

    private void BackToList()
    {
        _isInList = true;
        _downloadVisible = false;
        _downloadNotice = "";
        _notice = "";
        Invalidate();
    }

    private void BeginDownload(OnlineScript script)
    {
        _downloadVisible = true;
        _downloadName = ScriptFileStore.SanitizeScriptName(script.Name) ?? script.Name;
        _downloadNotice = "";
        Invalidate();
    }

    private void ConfirmDownload(OnlineScript script)
    {
        var status = ScriptFileStore.SaveUserScript(_downloadName, script.Script, out var path, out var error);
        switch (status)
        {
            case ScriptFileStore.SaveStatus.Success:
                _downloadNotice = $"{ViewHelpers.L("SaveSucceed", "File saved!")} {Path.GetFileName(path)}";
                _downloadVisible = false;
                break;
            case ScriptFileStore.SaveStatus.Exists:
                _downloadNotice = $"{ViewHelpers.L("LuaExist", "File is exist!")} {ViewHelpers.L("OnlineScriptDownloadRename", "Please choose another file name.")}";
                break;
            case ScriptFileStore.SaveStatus.InvalidName:
                _downloadNotice = ViewHelpers.L("OnlineScriptInvalidName", "Invalid file name. Please choose another file name.");
                break;
            default:
                _downloadNotice = $"{ViewHelpers.L("OnlineScriptSaveFailed", "Save script failed:")} {error}";
                break;
        }
        Invalidate();
    }

    private async void OpenUrl(string? url)
    {
        if (!PlatformOpenService.IsSafeHttpUrl(url, out var safeUrl)) return;
        var opened = await PlatformOpenService.OpenUrlAsync(safeUrl);
        if (opened) return;
        // 本页没有通用状态条，把平台打开失败直接呈现在列表/详情页，避免静默失败。
        _notice = string.Format(
            ViewHelpers.L("ArcStatusOpenUrlFailed", "Open URL failed: {0}"),
            PlatformOpenService.BuildFailureDetail(safeUrl!, null));
        if (!IsMounted) return;
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private async Task LoadAsync(int generation, CancellationTokenSource cts)
    {
        _progress = 0;
        _pagesLoaded = 0;
        _progressIndeterminate = true;
        using var scope = cts;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(OverallTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(scope.Token, timeout.Token);
        var cancelToken = linked.Token;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var bearerToken = (await LimitedHttpRead.GetStringAsync(
                client, "https://llcom.papapoi.com/token.txt", cancelToken, "llcom").ConfigureAwait(false)).Trim();

            var scripts = await OnlineScriptPaging.LoadAllAsync(async after =>
            {
                // 旧 UI Global.GetOnlineScripts 通过 totalCount 上报 (pages, total/100) 进度；
                // 此处在查询中补 totalCount 并从每页响应解析，得到真实百分比（不改动分页纯逻辑层）。
                var query = OnlineScriptPaging.BuildQuery(after).Replace("{ pageInfo", "{ totalCount pageInfo");
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql");
                request.Headers.TryAddWithoutValidation("User-Agent", "llcom");
                request.Headers.TryAddWithoutValidation("Authorization", $"bearer {bearerToken}");
                request.Content = new StringContent(
                    "{\"query\":" + Newtonsoft.Json.JsonConvert.SerializeObject(query) + "}",
                    System.Text.Encoding.UTF8,
                    "application/json");
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await LimitedHttpRead.ReadStringAsync(response, cancelToken).ConfigureAwait(false);
                if (!_loadGuard.IsCurrent(generation) || !IsMounted) return json;
                _pagesLoaded++;
                try
                {
                    var total = (int?)Newtonsoft.Json.Linq.JObject.Parse(json)["data"]?["repository"]?["discussions"]?["totalCount"];
                    if (total is > 0)
                    {
                        var totalPages = Math.Max(1, (total.Value + OnlineScriptPaging.PageSize - 1) / OnlineScriptPaging.PageSize);
                        _progress = (int)Math.Min(100, Math.Round(_pagesLoaded * 100.0 / totalPages));
                        _progressIndeterminate = false;
                    }
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    // 解析失败时保留不确定进度，不伪造百分比。
                }
                var dispatcher = Root?.Platform.Backend?.Dispatcher;
                if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
                else dispatcher.Post(Invalidate);
                return json;
            });

            if (!_loadGuard.IsCurrent(generation) || !IsMounted) return;
            _scripts.Clear();
            _scripts.AddRange(scripts);
            _progress = 100;
            _progressIndeterminate = false;
            _status = string.Format(ViewHelpers.L("ArcOnlineScriptsCount", "{0} scripts"), _scripts.Count);
        }
        catch (Exception ex)
        {
            if (!_loadGuard.IsCurrent(generation) || !IsMounted) return;
            var reason = timeout.IsCancellationRequested
                ? $"timed out after {OverallTimeoutSeconds}s"
                : ex.Message;
            _status = string.Format(ViewHelpers.L("ArcStatusOnlineScriptsLoadFailed", "Load failed: {0}"), reason);
            DeviceState.Shared.Add(_status);
        }
        finally
        {
            _loadGuard.TryFinish(generation);
            if (ReferenceEquals(_loadCts, cts)) _loadCts = null;
            if (_loadGuard.IsCurrent(generation) && IsMounted) Invalidate();
        }
    }
}

/// <summary>
/// 流式读取 HTTP 响应并限制单响应最大字节数，避免无上限响应体耗尽内存；
/// 配合调用方的总体 CancellationToken 超时限制整次加载时长。
/// </summary>
internal static class LimitedHttpRead
{
    public const int MaxResponseBytes = 8 * 1024 * 1024; // 8MB
    private const int ChunkSize = 16 * 1024;

    public static async Task<string> GetStringAsync(
        HttpClient client, string url, CancellationToken token, string? userAgent = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (userAgent is not null)
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var response = await client.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await ReadStringAsync(response, token).ConfigureAwait(false);
    }

    public static async Task<string> ReadStringAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            throw new IOException($"Response body exceeds {MaxResponseBytes / (1024 * 1024)}MB limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[ChunkSize];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > MaxResponseBytes)
                throw new IOException($"Response body exceeds {MaxResponseBytes / (1024 * 1024)}MB limit.");
            buffer.Write(chunk, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }
}

/// <summary>
/// 页面异步加载状态机：保证首次加载只触发一次、并发刷新不重复请求，
/// 卸载后通过 generation 递增丢弃在途回调，避免更新已销毁组件。
/// 纯逻辑实现，不依赖网络或 UI 线程，便于单元测试。
/// </summary>
public sealed class PageAsyncLoadGuard
{
    private int _generation;
    private bool _loading;
    private bool _initialStarted;

    public bool IsLoading => _loading;
    public bool InitialStarted => _initialStarted;
    public int Generation => _generation;

    public bool TryStartInitial()
    {
        if (_initialStarted) return false;
        _initialStarted = true;
        return TryStart();
    }

    public bool TryStart()
    {
        if (_loading) return false;
        _loading = true;
        _generation++;
        return true;
    }

    public bool IsCurrent(int generation) => generation == _generation;

    public bool TryFinish(int generation)
    {
        if (!IsCurrent(generation) || !_loading) return false;
        _loading = false;
        return true;
    }

    public void CancelPending()
    {
        // 卸载时若初始加载仍在途，则本次加载并未成功完成：重置 _initialStarted，
        // 否则缓存页面实例切回后 TryStartInitial 会一直返回 false，永久停在加载态。
        if (_loading) _initialStarted = false;
        _loading = false;
        _generation++;
    }
}
