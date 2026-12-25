using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;

namespace Llcom.Arc.Services;

/// <summary>
/// 基于 TcpListener 的轻量 HTTP/1.1 MCP Streamable HTTP 服务端（JSON 响应模式，无状态）。
/// 每条连接只服务一个请求并返回 Connection: close，规避 Unix 托管 HttpListener 的连接复用竞态。
/// </summary>
public sealed class McpHttpServer
{
    public const string DefaultHost = "127.0.0.1";
    public const int UnsetPort = 0;
    private const string PortRequiredError = "请先设置 MCP 监听端口（1-65535） / Set an MCP listen port first (1-65535)";

    private const int MaxRequestBodyBytes = 1024 * 1024;
    private const int MaxHeaderBytes = 16 * 1024;
    private const int ClientTimeoutMs = 15_000;
    private const string McpPath = "/mcp";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private readonly object _gate = new();
    private TcpListener[] _listeners = Array.Empty<TcpListener>();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _host = DefaultHost;
    private int _port = UnsetPort;
    private bool _isRunning;
    private string? _lastError;

    public static McpHttpServer Shared { get; } = new();

    private McpHttpServer() { }

    public bool IsRunning { get { lock (_gate) return _isRunning; } }

    public string? LastError { get { lock (_gate) return _lastError; } }

    /// <summary>当前（或待启动）的 MCP 端点，格式 http://{host}:{port}/mcp；未设置有效端口时为空字符串。</summary>
    public string Endpoint
    {
        get
        {
            lock (_gate)
                return IsValidPort(_port) ? $"http://{FormatHostForUrl(_host)}:{_port}{McpPath}" : "";
        }
    }

    /// <summary>仅本机双栈监听时的 IPv6 回环端点示例，供 UI 状态文案展示；未设置有效端口时为空字符串。</summary>
    public string Ipv6LoopbackEndpoint
    {
        get
        {
            lock (_gate)
                return IsValidPort(_port) && IsLoopbackHost(_host)
                    ? $"http://[::1]:{_port}{McpPath}"
                    : "";
        }
    }

    /// <summary>含 IPv6 回环示例的端点提示，例如 http://127.0.0.1:9000/mcp (IPv6: http://[::1]:9000/mcp)。</summary>
    public string EndpointHint
    {
        get
        {
            lock (_gate)
            {
                if (!IsValidPort(_port)) return "";
                var primary = $"http://{FormatHostForUrl(_host)}:{_port}{McpPath}";
                return IsLoopbackHost(_host)
                    ? $"{primary} (IPv6: http://[::1]:{_port}{McpPath})"
                    : primary;
            }
        }
    }

    public event EventHandler? StateChanged;

    /// <summary>清洗监听主机：空/非法值回退默认 127.0.0.1；允许 IPv4、主机名与 IPv6 字面量。</summary>
    public static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return DefaultHost;
        var text = host.Trim();
        if (text.Length > 255) return DefaultHost;
        foreach (var c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or ':'))
                return DefaultHost;
        }
        if (text.Contains(':'))
            return IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6
                ? text
                : DefaultHost;
        return text;
    }

    /// <summary>监听端口有效范围：1..65535；无默认端口，未设置时为 UnsetPort(0)。</summary>
    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    /// <summary>清洗监听端口：仅接受 1..65535，其余归为未设置 UnsetPort(0)。</summary>
    public static int NormalizePort(int port) => IsValidPort(port) ? port : UnsetPort;

    /// <summary>
    /// 按 Global.setting.mcpEnabled/mcpHost/mcpPort 同步服务端状态；配置变化时停止并重启。
    /// 已启用但未设置有效端口时不启动监听，仅记录端口提示。
    /// 任何异常仅写入 LastError，不抛出。
    /// </summary>
    public void StartIfEnabled()
    {
        bool raise;
        string endpointNotice = "";
        lock (_gate)
        {
            var setting = Global.setting;
            if (!setting.mcpEnabled)
            {
                raise = StopCore();
            }
            else if (!IsValidPort(setting.mcpPort))
            {
                var hadPortError = !_isRunning && _listeners.Length == 0 && _cts is null
                    && _lastError == PortRequiredError;
                raise = StopCore() || !hadPortError;
                _host = NormalizeHost(setting.mcpHost);
                _port = UnsetPort;
                _lastError = PortRequiredError;
                _isRunning = false;
            }
            else
            {
                var host = NormalizeHost(setting.mcpHost);
                var port = NormalizePort(setting.mcpPort);
                if (_isRunning && _host == host && _port == port && _listeners.Length > 0)
                {
                    raise = false;
                }
                else
                {
                    StopCore();
                    _host = host;
                    _port = port;
                    _lastError = null;
                    raise = true;
                    try
                    {
                        var listeners = CreateListeners(host, port);
                        var cts = new CancellationTokenSource();
                        _listeners = listeners;
                        _cts = cts;
                        _isRunning = true;
                        _loop = Task.Run(() => AcceptLoopAsync(listeners, cts.Token));
                        if (IsLoopbackHost(host))
                            // 在未改语言资源的前提下，用现有 ArcMcpRunning 前缀输出可复制的 IPv6 端点示例。
                            endpointNotice = ViewHelpers.L("ArcMcpRunning", "MCP endpoint: ") + EndpointHint;
                    }
                    catch (Exception ex)
                    {
                        _lastError = ex.Message;
                        _isRunning = false;
                        _listeners = Array.Empty<TcpListener>();
                        _cts = null;
                        _loop = null;
                    }
                }
            }
        }
        if (raise) StateChanged?.Invoke(this, EventArgs.Empty);
        if (!string.IsNullOrEmpty(endpointNotice))
        {
            try { DeviceState.Shared.Add(endpointNotice); }
            catch { }
        }
    }

    /// <summary>停止监听并释放连接资源。</summary>
    public void Stop()
    {
        bool raise;
        lock (_gate) raise = StopCore();
        if (raise) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>需在 _gate 内调用。</summary>
    private bool StopCore()
    {
        var wasActive = _listeners.Length > 0 || _cts is not null || _isRunning || _lastError is not null;
        var cts = _cts;
        var loop = _loop;
        cts?.Cancel();
        foreach (var listener in _listeners)
            try { listener.Stop(); } catch { }
        _listeners = Array.Empty<TcpListener>();
        _cts = null;
        _loop = null;
        _isRunning = false;
        _lastError = null;
        if (cts != null && loop != null)
            _ = loop.ContinueWith(_ => cts.Dispose(), TaskScheduler.Default);
        else
            cts?.Dispose();
        return wasActive;
    }

    private static string FormatHostForUrl(string host) =>
        host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    /// <summary>监听主机是否仅解析到本机回环地址（localhost / 127.0.0.1 / ::1 / 其它回环地址）。</summary>
    public static bool IsLoopbackHost(string host)
    {
        if (host is "localhost" or "127.0.0.1" or "::1") return true;
        if (IPAddress.TryParse(host, out var parsed)) return IPAddress.IsLoopback(parsed);
        try
        {
            var addresses = Dns.GetHostAddresses(host);
            return addresses.Length > 0 && addresses.All(IPAddress.IsLoopback);
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// 解析监听地址：回环主机同时绑定 127.0.0.1 与 [::1] 两个回环套接字（仅本机、双栈可达）；
    /// 显式通配 :: 绑定 IPv6Any + DualMode；其余保持原语义。
    /// </summary>
    public static IPAddress[] ResolveBindAddresses(string host)
    {
        if (host is "0.0.0.0" or "+") return [IPAddress.Any];
        if (host == "::") return [IPAddress.IPv6Any];
        if (IsLoopbackHost(host)) return [IPAddress.IPv6Loopback, IPAddress.Loopback];
        if (IPAddress.TryParse(host, out var parsed)) return [parsed];
        var addresses = Dns.GetHostAddresses(host);
        var first = addresses.FirstOrDefault(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            ?? throw new InvalidOperationException($"Cannot resolve MCP host: {host}");
        return [first];
    }

    private static TcpListener[] CreateListeners(string host, int port)
    {
        var addresses = ResolveBindAddresses(host);
        var listeners = new List<TcpListener>(addresses.Length);
        try
        {
            foreach (var address in addresses)
            {
                var listener = new TcpListener(address, port);
                if (Equals(address, IPAddress.IPv6Any))
                {
                    // IPv6Any 上显式双栈，Windows 默认 v6-only 与 Unix 默认双栈行为不一致。
                    try
                    {
                        listener.Server.DualMode = true;
                    }
                    catch (Exception ex) when (ex is SocketException or NotSupportedException or ObjectDisposedException)
                    {
                        listener.Stop();
                        throw new NotSupportedException(
                            "Dual-stack listening on [::] is not supported on this platform; use 0.0.0.0 or a loopback host.",
                            ex);
                    }
                }
                // 独占端口，避免 Windows 端口劫持与 Unix 默认复用语义漂移。
                listener.ExclusiveAddressUse = true;
                listener.Start();
                listeners.Add(listener);
            }
            return listeners.ToArray();
        }
        catch
        {
            foreach (var listener in listeners)
                try { listener.Stop(); } catch { }
            // 系统禁用 IPv6 时，回环主机回退到 IPv4 回环单监听，仍严格仅本机可达。
            if (IsLoopbackHost(host) && addresses.Length > 1)
            {
                var fallback = new TcpListener(IPAddress.Loopback, port);
                fallback.ExclusiveAddressUse = true;
                fallback.Start();
                return [fallback];
            }
            throw;
        }
    }

    private static async Task AcceptLoopAsync(TcpListener[] listeners, CancellationToken token)
    {
        var tasks = listeners.Select(listener => AcceptOneAsync(listener, token)).ToArray();
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private static async Task AcceptOneAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync().WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }
            catch
            {
                break;
            }
            // 每条连接独立任务，避免单实例锁/串口操作阻塞接受循环。
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        NetworkStream? stream = null;
        try
        {
            using (client)
            {
                client.ReceiveTimeout = ClientTimeoutMs;
                client.SendTimeout = ClientTimeoutMs;
                stream = client.GetStream();
                var request = await ReadRequestAsync(stream).ConfigureAwait(false);
                if (request is null) return;
                if (request.TooLarge)
                {
                    await WriteHttpResponseAsync(stream, 413, null, Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }
                if (request.BadRequest)
                {
                    await WriteHttpResponseAsync(stream, 400, null, Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }
                await HandleRequestAsync(stream, request).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            if (stream is not null)
            {
                try
                {
                    await WriteHttpResponseAsync(stream, 500, null, Array.Empty<byte>()).ConfigureAwait(false);
                }
                catch { }
            }
        }
    }

    private static async Task HandleRequestAsync(NetworkStream stream, HttpRequest request)
    {
        if (!string.Equals(request.Path, McpPath, StringComparison.OrdinalIgnoreCase))
        {
            await WriteHttpResponseAsync(stream, 404, null, Array.Empty<byte>()).ConfigureAwait(false);
            return;
        }
        if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteHttpResponseAsync(stream, 405, null, Array.Empty<byte>()).ConfigureAwait(false);
            return;
        }

        var json = Utf8.GetString(request.Body).TrimStart('\uFEFF');
        if (McpProtocol.IsNotification(json))
        {
            await WriteHttpResponseAsync(stream, 202, null, Array.Empty<byte>()).ConfigureAwait(false);
            return;
        }

        var responseJson = McpProtocol.Dispatch(json, McpTools.Shared);
        if (string.IsNullOrEmpty(responseJson))
        {
            await WriteHttpResponseAsync(stream, 202, null, Array.Empty<byte>()).ConfigureAwait(false);
            return;
        }

        var accept = request.GetHeader("Accept") ?? "";
        var wantsSse = accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)
            && !accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
        var payload = wantsSse
            ? $"event: message\ndata: {responseJson}\n\n"
            : responseJson;
        var contentType = wantsSse ? "text/event-stream; charset=utf-8" : "application/json; charset=utf-8";
        await WriteHttpResponseAsync(stream, 200, contentType, Utf8.GetBytes(payload)).ConfigureAwait(false);
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream)
    {
        using var headerBuffer = new MemoryStream();
        var chunk = new byte[8192];
        int headerEnd;
        while (true)
        {
            var read = await stream.ReadAsync(chunk).ConfigureAwait(false);
            if (read <= 0) break;
            headerBuffer.Write(chunk, 0, read);
            headerEnd = FindHeaderEnd(headerBuffer.GetBuffer(), (int)headerBuffer.Length);
            if (headerEnd >= 0) break;
            if (headerBuffer.Length > MaxHeaderBytes) return new HttpRequest { TooLarge = true };
        }
        var total = (int)headerBuffer.Length;
        if (total == 0) return null;
        headerEnd = FindHeaderEnd(headerBuffer.GetBuffer(), total);
        if (headerEnd < 0) return new HttpRequest { BadRequest = true };

        var allBytes = headerBuffer.ToArray();
        var headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2) return new HttpRequest { BadRequest = true };

        var request = new HttpRequest
        {
            Method = requestLine[0],
            Path = requestLine[1].Split('?')[0].TrimEnd('/'),
        };
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                request.Headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        var contentLengthText = request.GetHeader("Content-Length");
        var contentLength = 0;
        if (!string.IsNullOrEmpty(contentLengthText))
        {
            if (!int.TryParse(contentLengthText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength))
                return new HttpRequest { BadRequest = true };
            if (contentLength > MaxRequestBodyBytes) return new HttpRequest { TooLarge = true };
        }

        var bodyStart = headerEnd + 4;
        var alreadyRead = Math.Max(0, total - bodyStart);
        using var bodyBuffer = new MemoryStream(contentLength);
        if (alreadyRead > 0)
            bodyBuffer.Write(allBytes, bodyStart, Math.Min(alreadyRead, contentLength));
        while (bodyBuffer.Length < contentLength)
        {
            var want = Math.Min(chunk.Length, contentLength - (int)bodyBuffer.Length);
            var read = await stream.ReadAsync(chunk.AsMemory(0, want)).ConfigureAwait(false);
            if (read <= 0) break;
            bodyBuffer.Write(chunk, 0, read);
        }
        request.Body = bodyBuffer.ToArray();
        return request;
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string? contentType, byte[] body)
    {
        var reason = statusCode switch
        {
            200 => "OK",
            202 => "Accepted",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            413 => "Payload Too Large",
            500 => "Internal Server Error",
            _ => "OK",
        };
        var headers = new StringBuilder();
        headers.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(reason).Append("\r\n");
        if (!string.IsNullOrEmpty(contentType))
            headers.Append("Content-Type: ").Append(contentType).Append("\r\n");
        headers.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (statusCode == 405) headers.Append("Allow: POST\r\n");
        headers.Append("Connection: close\r\n\r\n");

        var headerBytes = Utf8.GetBytes(headers.ToString());
        await stream.WriteAsync(headerBytes).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private sealed class HttpRequest
    {
        public string Method = "";
        public string Path = "";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = Array.Empty<byte>();
        public bool TooLarge;
        public bool BadRequest;

        public string? GetHeader(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }
}
