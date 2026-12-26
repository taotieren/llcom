using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

public sealed record MqttSubscription(string Topic, int Qos);

public sealed class MqttMessageEventArgs : EventArgs
{
    public MqttMessageEventArgs(string topic, byte[] payload, int qos)
    {
        Topic = topic;
        Payload = payload;
        Qos = qos;
    }

    public string Topic { get; }
    public byte[] Payload { get; }
    public int Qos { get; }
}

/// <summary>
/// MQTT client wrapper. Uses MQTTnet 4.x API to stay compatible with the historical llcom workflow.
/// </summary>
public sealed class MqttChannel : IDisposable
{
    private static readonly MqttFactory Factory = new();
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private readonly IMqttClient _client = Factory.CreateMqttClient();
    private readonly object _subscriptionsLock = new();
    private readonly List<MqttSubscription> _subscriptions = new();
    /// <summary>
    /// 本次连接尝试失败产生的 Error 状态原文；用于阻止 MQTTnet 在连接失败后
    /// 异步补发的 DisconnectedAsync 覆写具体错误原因。每次重试/成功/主动断开时复位。
    /// </summary>
    private string? _connectError;

    public static MqttChannel Shared { get; } = new();

    public static MqttChannel Create() => new();

    public bool IsConnected => _client.IsConnected;

    public string Status { get; private set; } = "Stopped";

    /// <summary>当前已订阅的主题与 QoS；异常断线保留并在重连后自动重订，主动 DisconnectAsync 时清空。</summary>
    public IReadOnlyList<MqttSubscription> Subscriptions
    {
        get { lock (_subscriptionsLock) return _subscriptions.ToArray(); }
    }

    public event EventHandler<string>? StatusChanged;

    public event EventHandler<MqttMessageEventArgs>? MessageReceived;

    public event EventHandler? SubscriptionsChanged;

    private MqttChannel()
    {
        _client.ConnectedAsync += async e =>
        {
            Volatile.Write(ref _connectError, null);
            SetStatus("Connected");
            // 异常断线后重连成功时，按保存的订阅列表自动重订，避免断线丢订阅。
            await RestoreSubscriptionsAsync().ConfigureAwait(false);
            Logger.ShowRawData("MQTT event: ✔ connected", Array.Empty<byte>(), false);
        };

        _client.DisconnectedAsync += e =>
        {
            // 连接失败后 MQTTnet 会异步补发 DisconnectedAsync；若当前状态仍是本次连接
            // 失败的错误，保留具体原因（连接被拒/证书异常/超时等），不被 "Disconnected" 覆写。
            if (string.Equals(Volatile.Read(ref _connectError), Status, StringComparison.Ordinal))
            {
                Logger.ShowRawData("MQTT event: ❌ disconnected (connect error preserved)", Array.Empty<byte>(), false);
                return Task.CompletedTask;
            }
            // 异常断线不清空订阅，交由 ConnectedAsync 恢复；主动 DisconnectAsync 会清空。
            Volatile.Write(ref _connectError, null);
            SetStatus("Disconnected");
            Logger.ShowRawData("MQTT event: ❌ disconnected", Array.Empty<byte>(), false);
            return Task.CompletedTask;
        };

        _client.ApplicationMessageReceivedAsync += e =>
        {
            var payload = e.ApplicationMessage.PayloadSegment.ToArray();
            var qos = (int)e.ApplicationMessage.QualityOfServiceLevel;
            var topic = e.ApplicationMessage.Topic;
            MessageReceived?.Invoke(this, new MqttMessageEventArgs(topic, payload, qos));
            DeviceState.Shared.Add($"MQTT RX {topic}: {payload.Length} bytes");
            Logger.ShowRawData($"MQTT → {topic}({qos})", payload, false);
            LuaApis.SendChannelsReceived("mqtt", new { topic, payload, qos });
            return Task.CompletedTask;
        };

        LuaApis.SendChannelsRegister("mqtt", (_, table) =>
        {
            if (!IsConnected || table == null) return false;
            try
            {
                var topic = table["topic"] as string ?? "";
                var payload = LuaApis.ToBytes(table["payload"]);
                var qos = ToQos(table["qos"]);
                return PublishAsync(topic, payload, qos).GetAwaiter().GetResult();
            }
            catch
            {
                return false;
            }
        });
    }

    public async Task<bool> ConnectAsync()
    {
        try
        {
            if (IsConnected) return true;
            // 新一轮连接尝试复位上一次失败错误，避免后续 DisconnectedAsync 误判为连接失败。
            Volatile.Write(ref _connectError, null);
            SetStatus("Connecting...");
            // 让同步失败（如证书配置异常）在调用方写入 pending 状态之后再上报 Error，
            // 避免调用方 post-action 的 "Connecting..." 覆盖错误终态。
            await Task.Delay(1).ConfigureAwait(false);
            var s = Global.setting;
            var builder = Factory.CreateClientOptionsBuilder()
                .WithClientId(s.mqttClientID)
                .WithCredentials(s.mqttUser, s.mqttPassword)
                .WithKeepAlivePeriod(TimeSpan.FromSeconds(s.mqttKeepAlive > 0 ? s.mqttKeepAlive : 120))
                .WithCleanSession(s.mqttCleanSession);

            if (s.mqttWs)
            {
                var scheme = s.mqttTLS ? "wss" : "ws";
                var wsUri = $"{scheme}://{s.mqttServer}:{s.mqttPort}{s.mqttWsPath}";
                builder.WithWebSocketServer(o => o.WithUri(wsUri));
            }
            else
            {
                builder.WithTcpServer(s.mqttServer, s.mqttPort);
            }

            if (s.mqttTLS)
            {
                builder.WithTlsOptions(o =>
                {
                    o.UseTls();
                    if (s.mqttTLSCert)
                    {
                        if (!string.IsNullOrWhiteSpace(s.mqttTLSCertCaPath) && File.Exists(s.mqttTLSCertCaPath))
                        {
                            var ca = new X509Certificate2Collection();
                            ca.ImportFromPemFile(s.mqttTLSCertCaPath);
                            o.WithTrustChain(ca);
                        }
                        if (!string.IsNullOrWhiteSpace(s.mqttTLSCertClientPath) && File.Exists(s.mqttTLSCertClientPath))
                        {
                            var clientCertificate = X509CertificateLoader.LoadPkcs12FromFile(
                                s.mqttTLSCertClientPath,
                                s.mqttTLSCertClientPassword);
                            o.WithClientCertificates(new X509Certificate2Collection(clientCertificate));
                        }
                    }
                    else
                    {
                        o.WithAllowUntrustedCertificates(true).WithIgnoreCertificateChainErrors(true);
                    }
                });
            }

            using var connectCts = new CancellationTokenSource(ConnectTimeout);
            await _client.ConnectAsync(builder.Build(), connectCts.Token).ConfigureAwait(false);
            Volatile.Write(ref _connectError, null);
            // ConnectedAsync 已触发自动重订；若重订失败则保留 Error，不用 Connected 覆盖。
            if (!Status.StartsWith("Error:", StringComparison.Ordinal))
                SetStatus("Connected");
            return true;
        }
        catch (OperationCanceledException)
        {
            var error = $"Error: connect timed out after {ConnectTimeout.TotalSeconds:F0}s";
            Volatile.Write(ref _connectError, error);
            SetStatus(error);
            return false;
        }
        catch (Exception ex)
        {
            var error = $"Error: {ex.Message}";
            Volatile.Write(ref _connectError, error);
            SetStatus(error);
            return false;
        }
    }

    public async Task DisconnectAsync()
    {
        try
        {
            Volatile.Write(ref _connectError, null);
            if (IsConnected) await _client.DisconnectAsync();
            SetStatus("Disconnected");
        }
        catch (Exception ex)
        {
            SetStatus($"Error: {ex.Message}");
        }
        finally
        {
            // 主动断开按旧 UI 语义清空订阅；异常断线不经过本方法，订阅得以保留并自动重订。
            ClearSubscriptions();
        }
    }

    public async Task<bool> SubscribeAsync(string topic, int qos)
    {
        try
        {
            if (!IsConnected) return false;
            var level = Math.Clamp(qos, 0, 2);
            var filter = Factory.CreateTopicFilterBuilder()
                .WithTopic(topic)
                .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)level)
                .Build();
            var options = Factory.CreateSubscribeOptionsBuilder().WithTopicFilter(filter).Build();
            await _client.SubscribeAsync(options, CancellationToken.None);
            AddSubscription(topic, level);
            SetStatus($"Subscribed: {topic}(QoS {level})");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Error: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> UnsubscribeAsync(string topic)
    {
        try
        {
            if (!IsConnected) return false;
            var options = Factory.CreateUnsubscribeOptionsBuilder()
                .WithTopicFilter(topic)
                .Build();
            await _client.UnsubscribeAsync(options, CancellationToken.None);
            RemoveSubscription(topic);
            SetStatus($"Unsubscribed: {topic}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Error: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> PublishAsync(string topic, byte[] payload, int qos)
    {
        try
        {
            if (!IsConnected) return false;
            var level = Math.Clamp(qos, 0, 2);
            var message = Factory.CreateApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(payload)
                .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)level)
                .Build();
            await _client.PublishAsync(message, CancellationToken.None);
            Logger.ShowRawData($"MQTT ← {topic}({level})", payload ?? Array.Empty<byte>(), true);
            SetStatus($"Published: {topic}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Error: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        ClearSubscriptions();
        if (IsConnected)
            _ = DisconnectAsync();
        _client.Dispose();
    }

    /// <summary>连接成功后按保存的订阅列表自动重订，逐条容错以免单条失败影响整条连接。</summary>
    private async Task RestoreSubscriptionsAsync()
    {
        MqttSubscription[] saved;
        lock (_subscriptionsLock)
            saved = _subscriptions.ToArray();
        foreach (var sub in saved)
        {
            try
            {
                var level = Math.Clamp(sub.Qos, 0, 2);
                var filter = Factory.CreateTopicFilterBuilder()
                    .WithTopic(sub.Topic)
                    .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)level)
                    .Build();
                var options = Factory.CreateSubscribeOptionsBuilder().WithTopicFilter(filter).Build();
                await _client.SubscribeAsync(options, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SetStatus($"Error: resubscribe {sub.Topic}: {ex.Message}");
                return;
            }
        }
    }

    private void AddSubscription(string topic, int qos)
    {
        lock (_subscriptionsLock)
        {
            var index = _subscriptions.FindIndex(s => s.Topic == topic);
            if (index >= 0)
            {
                if (_subscriptions[index].Qos == qos) return;
                _subscriptions[index] = new MqttSubscription(topic, qos);
            }
            else
            {
                _subscriptions.Add(new MqttSubscription(topic, qos));
            }
        }
        SubscriptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveSubscription(string topic)
    {
        bool removed;
        lock (_subscriptionsLock)
            removed = _subscriptions.RemoveAll(s => s.Topic == topic) > 0;
        if (removed)
            SubscriptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearSubscriptions()
    {
        lock (_subscriptionsLock)
        {
            if (_subscriptions.Count == 0) return;
            _subscriptions.Clear();
        }
        SubscriptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// NLua 1.7.9 的 Lua 数值可能是 double（如 1.0），旧 UI 用 t.Get&lt;int&gt;("qos") 可正确转换。
    /// 兼容常见数值类型并钳制到 MQTT 允许的 0..2，避免 qos 丢失或越界。
    /// </summary>
    private static int ToQos(object? value) => value switch
    {
        long l => (int)Math.Clamp(l, 0, 2),
        int i => Math.Clamp(i, 0, 2),
        short s => Math.Clamp((int)s, 0, 2),
        sbyte sb => Math.Clamp((int)sb, 0, 2),
        byte b => Math.Clamp((int)b, 0, 2),
        ushort us => Math.Clamp((int)us, 0, 2),
        uint u => (int)Math.Clamp(u, 0u, 2u),
        ulong ul => (int)Math.Clamp(ul, 0ul, 2ul),
        double d => ToQosFloating(d),
        float f => ToQosFloating(f),
        decimal m => (int)Math.Clamp(Math.Round(m), 0, 2),
        // NLua/自定义包装可能给出其它 IConvertible 数值类型；按数值转换并钳制 0..2，
        // bool/char/string/DateTime 等非数值 TypeCode 仍归 0。
        IConvertible c when c.GetTypeCode() is >= TypeCode.SByte and <= TypeCode.Decimal
            => ToQosFloating(c.ToDouble(System.Globalization.CultureInfo.InvariantCulture)),
        _ => 0,
    };

    private static int ToQosFloating(double value)
        => double.IsFinite(value) ? (int)Math.Clamp(Math.Round(value), 0, 2) : 0;

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }
}
