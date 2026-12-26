using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class MqttPage : Component
{
    private readonly MqttChannel _mqtt = MqttChannel.Shared;
    private string _status = "";
    // 页面本地校验/等待提示：Build() 每次都会从 _mqtt.Status 刷新，
    // 若直接写 _status 会被下一次重建覆盖，导致错误与等待提示完全不可见。
    private string? _localStatus;
    private int _statusGeneration;
    private int _subscribeQos;
    private int _publishQos;

    protected override void OnMount()
    {
        _mqtt.StatusChanged -= OnMqttStatusChanged;
        _mqtt.StatusChanged += OnMqttStatusChanged;
        _mqtt.SubscriptionsChanged -= OnMqttChanged;
        _mqtt.SubscriptionsChanged += OnMqttChanged;
    }

    protected override void OnUnmount()
    {
        _mqtt.StatusChanged -= OnMqttStatusChanged;
        _mqtt.SubscriptionsChanged -= OnMqttChanged;
    }

    protected override Node Build()
    {
        var setting = Global.setting;
        _status = _localStatus ?? _mqtt.Status;
        // 对齐旧 UI MqttTestPage.xaml:107：连接时禁用连接参数，避免运行中改 broker/TLS 配置。
        var locked = _mqtt.IsConnected;

        var server = BindText(setting.mqttServer, value => setting.mqttServer = value, ViewHelpers.L("ArcBroker", "Broker"), !locked);
        var port = BindText(setting.mqttPort.ToString(), value =>
        {
            if (int.TryParse(value, out var v) && v > 0) setting.mqttPort = v;
        }, ViewHelpers.L("ArcPort", "Port"), !locked);
        var clientId = BindText(setting.mqttClientID, value => setting.mqttClientID = value, ViewHelpers.L("ArcClientId", "Client ID"), !locked);
        var user = BindText(setting.mqttUser, value => setting.mqttUser = value, ViewHelpers.L("ArcUser", "User"), !locked);
        var password = BindText(setting.mqttPassword, value => setting.mqttPassword = value, ViewHelpers.L("ArcPassword", "Password"), !locked);
        var keepAlive = BindText(setting.mqttKeepAlive.ToString(), value =>
        {
            if (int.TryParse(value, out var v) && v > 0) setting.mqttKeepAlive = v;
        }, ViewHelpers.L("ArcKeepAlive", "Keep alive"), !locked);

        var wsPath = BindText(setting.mqttWsPath, value => setting.mqttWsPath = value,
            ViewHelpers.L("ArcWsPath", "WebSocket path"), !locked);
        var caPath = BindText(setting.mqttTLSCertCaPath, value => setting.mqttTLSCertCaPath = value,
            ViewHelpers.L("ArcTlsCaPath", "CA certificate path (.crt)"), !locked);
        var clientPath = BindText(setting.mqttTLSCertClientPath, value => setting.mqttTLSCertClientPath = value,
            ViewHelpers.L("ArcTlsClientPath", "Client certificate path (.pfx)"), !locked);
        var clientPassword = BindText(setting.mqttTLSCertClientPassword, value => setting.mqttTLSCertClientPassword = value,
            ViewHelpers.L("ArcTlsClientPassword", "Client certificate password"), !locked);

        var publishTopic = BindText(setting.mqttPublishTopic, value => setting.mqttPublishTopic = value, ViewHelpers.L("ArcPublishTopic", "Publish topic"));
        var subscribeTopic = BindText(setting.mqttSubscribeTopic, value => setting.mqttSubscribeTopic = value, ViewHelpers.L("ArcSubscribeTopic", "Subscribe topic"));
        var payload = BindText(setting.dataToSend, value => setting.dataToSend = value, ViewHelpers.L("ArcPayload", "Payload"));
        var subscribeQos = QosSelector(_subscribeQos, qos => _subscribeQos = qos);
        var publishQos = QosSelector(_publishQos, qos => _publishQos = qos);

        var actions = ViewHelpers.Row();
        actions.Style = "flex-wrap:wrap;";
        actions.Children!.Add(Action(ViewHelpers.L("ArcConnect", "Connect"), () =>
        {
            if (_mqtt.IsConnected)
            {
                SetLocalStatus(ViewHelpers.StatusText(_mqtt.Status));
                return;
            }
            RunAsync(_mqtt.ConnectAsync, ViewHelpers.StatusText("Connecting..."), surfaceFailure: true);
        }, ButtonVariant.Primary));
        actions.Children!.Add(Action(ViewHelpers.L("ArcDisconnect", "Disconnect"), () =>
        {
            if (!_mqtt.IsConnected)
            {
                SetLocalStatus(ViewHelpers.StatusText(_mqtt.Status));
                return;
            }
            RunAsync(async () =>
            {
                await _mqtt.DisconnectAsync();
                return true;
            }, ViewHelpers.StatusText("Disconnecting..."));
        }, ButtonVariant.Danger));
        actions.Children!.Add(Action(ViewHelpers.L("ArcSubscribe", "Subscribe"), () =>
        {
            if (string.IsNullOrWhiteSpace(setting.mqttSubscribeTopic))
            {
                SetLocalStatus(ViewHelpers.StatusText("No subscribe topic"));
                return;
            }
            if (!_mqtt.IsConnected)
            {
                SetLocalStatus(ViewHelpers.StatusText("Error: MQTT is not connected"));
                return;
            }
            RunAsync(() => _mqtt.SubscribeAsync(setting.mqttSubscribeTopic, _subscribeQos), ViewHelpers.StatusText("Subscribing..."));
        }, ButtonVariant.Secondary));
        actions.Children!.Add(Action(ViewHelpers.L("ArcPublish", "Publish"), () =>
        {
            if (string.IsNullOrWhiteSpace(setting.mqttPublishTopic))
            {
                SetLocalStatus(ViewHelpers.StatusText("No publish topic"));
                return;
            }
            byte[] bytes;
            try
            {
                bytes = setting.mqttHex
                    ? HexCodec.Parse(setting.dataToSend)
                    : Global.GetEncoding().GetBytes(setting.dataToSend);
            }
            catch (Exception ex)
            {
                SetLocalStatus(ViewHelpers.StatusText($"Error: {ex.Message}"));
                return;
            }
            if (!_mqtt.IsConnected)
            {
                SetLocalStatus(ViewHelpers.StatusText("Error: MQTT is not connected"));
                return;
            }
            RunAsync(() => _mqtt.PublishAsync(setting.mqttPublishTopic, bytes, _publishQos),
                ViewHelpers.StatusText("Publishing..."));
        }, ButtonVariant.Secondary));

        var broker = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcBroker", "Broker"), server);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcPort", "Port"), port);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcClientId", "Client ID"), clientId);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcUser", "User"), user);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcPassword", "Password"), password);
        ViewHelpers.AddLabeled(broker, ViewHelpers.L("ArcKeepAlive", "Keep alive"), keepAlive);

        var options = ViewHelpers.Column(6);
        options.Children!.Add(CheckRow(ViewHelpers.L("ArcWebSocket", "WebSocket"), setting.mqttWs, value =>
        {
            setting.mqttWs = value;
            setting.Save();
            Invalidate();
        }, !locked));
        if (setting.mqttWs)
        {
            ViewHelpers.AddLabeled(options, ViewHelpers.L("ArcWsPath", "WebSocket path"), wsPath);
        }
        options.Children!.Add(CheckRow(ViewHelpers.L("ArcCleanSession", "Clean session"), setting.mqttCleanSession, value =>
        {
            setting.mqttCleanSession = value;
            setting.Save();
        }, !locked));
        options.Children!.Add(CheckRow(ViewHelpers.L("ArcTls", "TLS"), setting.mqttTLS, value =>
        {
            setting.mqttTLS = value;
            setting.Save();
            Invalidate();
        }, !locked));
        if (setting.mqttTLS)
        {
            options.Children!.Add(CheckRow(
                ViewHelpers.L("ArcTlsCert", "Specify certificate"),
                setting.mqttTLSCert,
                value =>
                {
                    setting.mqttTLSCert = value;
                    setting.Save();
                    Invalidate();
                }, !locked));
            if (setting.mqttTLSCert)
            {
                ViewHelpers.AddLabeled(options,
                    ViewHelpers.L("ArcTlsCaPath", "CA certificate path (.crt)"),
                    CertificatePathRow(caPath, value => setting.mqttTLSCertCaPath = value,
                        "ArcSelectCaCert", "Select CA certificate", "*.crt", !locked));
                ViewHelpers.AddLabeled(options,
                    ViewHelpers.L("ArcTlsClientPath", "Client certificate path (.pfx)"),
                    CertificatePathRow(clientPath, value => setting.mqttTLSCertClientPath = value,
                        "ArcSelectClientCert", "Select client certificate", "*.pfx", !locked));
                ViewHelpers.AddLabeled(options,
                    ViewHelpers.L("ArcTlsClientPassword", "Client certificate password"),
                    clientPassword);
            }
        }

        publishTopic.Style = "flex:1; min-width:0;";
        subscribeTopic.Style = "flex:1; min-width:0;";

        var publishField = ViewHelpers.Row(8);
        publishField.Style = "flex-wrap:wrap; align-items:center;";
        publishField.Children!.Add(publishTopic);
        publishField.Children!.Add(publishQos);
        // 对齐旧 UI MqttTestPage.xaml:93-96 的 HexCheckBox，绑定 setting.mqttHex。
        publishField.Children!.Add(CheckRow(ViewHelpers.L("ArcHex", "HEX"), setting.mqttHex, value =>
        {
            setting.mqttHex = value;
            setting.Save();
            Invalidate();
        }));

        var subscribeField = ViewHelpers.Row(8);
        subscribeField.Style = "flex-wrap:wrap; align-items:center;";
        subscribeField.Children!.Add(subscribeTopic);
        subscribeField.Children!.Add(subscribeQos);

        var topics = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(topics, ViewHelpers.L("ArcPublishTopic", "Publish topic"), publishField);
        ViewHelpers.AddLabeled(topics, ViewHelpers.L("ArcSubscribeTopic", "Subscribe topic"), subscribeField);
        ViewHelpers.AddLabeled(topics, ViewHelpers.L("ArcPayload", "Payload"), payload);
        topics.Children!.Add(actions);

        var subscriptions = ViewHelpers.Column(4);
        var currentSubscriptions = _mqtt.Subscriptions;
        if (currentSubscriptions.Count == 0)
        {
            subscriptions.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcNoSubscriptions", "No subscriptions")));
        }
        else
        {
            foreach (var subscription in currentSubscriptions)
            {
                var row = ViewHelpers.Row(8);
                row.Style = "flex-wrap:wrap; align-items:center;";
                var topicText = ViewHelpers.Text($"{subscription.Topic} (QoS {subscription.Qos})");
                topicText.Style = "font-size:12px; word-break:break-word; flex:1; min-width:0;";
                row.Children!.Add(topicText);
                row.Children!.Add(Action(
                    ViewHelpers.L("ArcUnsubscribe", "Unsubscribe"),
                    () =>
                    {
                        if (!_mqtt.IsConnected)
                        {
                            SetLocalStatus(ViewHelpers.StatusText("Error: MQTT is not connected"));
                            return;
                        }
                        RunAsync(() => _mqtt.UnsubscribeAsync(subscription.Topic),
                            ViewHelpers.StatusText("Unsubscribing..."));
                    },
                    ButtonVariant.Ghost));
                subscriptions.Children!.Add(row);
            }
        }
        topics.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcSubscriptions", "Subscriptions")));
        topics.Children!.Add(subscriptions);

        var status = ViewHelpers.Column(4);
        status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(_status)));
        foreach (var entry in DeviceState.Shared.Entries)
            status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(entry)));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcStatus", "Status"), ViewHelpers.L("ArcStatus", "Connection state and recent events"), status, ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcBroker", "Broker"), ViewHelpers.L("ArcConnection", "Connection settings"), broker, ArcIcons.Server));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcSecurity", "Security"), ViewHelpers.L("ArcOptions", "TLS and session options"), options, ArcIcons.ShieldCheck));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcTopics", "Topics"), ViewHelpers.L("ArcTopics", "Publish and subscribe"), topics, ArcIcons.SendHorizontal));
        return ViewHelpers.Section(ViewHelpers.L("ArcMqtt", "MQTT"), ViewHelpers.L("ArcMqttDesc", "Broker connection, subscriptions and publishing"), stack, ArcIcons.Cloud);
    }

    private ComboBox QosSelector(int selected, Action<int> changed)
    {
        var combo = new ComboBox
        {
            ItemsSource = new[] { "0", "1", "2" },
            DefaultSelectedIndex = Math.Clamp(selected, 0, 2),
        };
        combo.SelectedIndexChanged = index =>
        {
            // QoS 在点击订阅/发布时读取，无需整页重建导致输入框丢失焦点。
            changed(Math.Clamp(index, 0, 2));
        };
        return combo;
    }

    private static StackPanel CheckRow(string label, bool value, Action<bool> changed, bool enabled = true)
    {
        var box = new CheckBox { DefaultIsChecked = value, IsEnabled = enabled };
        box.IsCheckedChanged = v => changed(v ?? false);
        var row = ViewHelpers.Row(6);
        row.Children!.Add(box);
        row.Children!.Add(new Span(label) { Style = "font-size:12px;" });
        return row;
    }

    private StackPanel CertificatePathRow(
        TextBox box,
        Action<string> changed,
        string pickerKey,
        string pickerTitle,
        string pattern,
        bool enabled = true)
    {
        box.Style = "flex:1; min-width:120px;";
        var browse = ViewHelpers.ActionButton(
            ViewHelpers.L("ArcBrowse", "Browse"),
            () => _ = PickCertificateAsync(pickerKey, pickerTitle, pattern, path =>
            {
                box.Text = path;
                changed(path);
                Global.setting.Save();
            }),
            ButtonVariant.Ghost);
        browse.Disabled = !enabled;
        var row = ViewHelpers.Row(8);
        row.Children!.Add(box);
        row.Children!.Add(browse);
        return row;
    }

    private async Task PickCertificateAsync(
        string pickerKey, string pickerTitle, string pattern, Action<string> onPicked)
    {
        try
        {
            var type = new FilePickerFileType(pickerTitle) { Patterns = { pattern } };
            var options = new FilePickerOptions { Title = ViewHelpers.L(pickerKey, pickerTitle) };
            options.FileTypes.Add(type);
            var file = await Platform.Files.OpenFileAsync(options);
            if (file is null) return;
            onPicked(file.Path);
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Certificate selection failed: {ex.Message}"));
        }
    }

    private TextBox BindText(string value, Action<string> changed, string watermark, bool enabled = true)
    {
        var box = new TextBox { Text = value, Watermark = watermark, IsEnabled = enabled };
        box.TextChanged = text =>
        {
            changed(text);
            Global.setting.Save();
            _localStatus = null;
        };
        return box;
    }

    private AwA.Arc.Button Action(string text, Action onClick, ButtonVariant variant) =>
        ViewHelpers.ActionButton(text, onClick, variant);

    private void OnMqttStatusChanged(object? sender, string status)
    {
        // 通道真实状态优先于本地暂存提示，避免旧等待/校验文案盖住最终连接结果。
        Interlocked.Increment(ref _statusGeneration);
        _localStatus = null;
        OnMqttChanged(sender, EventArgs.Empty);
    }

    private void OnMqttChanged(object? sender, EventArgs e) => RefreshUi();

    private void RefreshUi()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private void SetLocalStatus(string status)
    {
        Interlocked.Increment(ref _statusGeneration);
        _localStatus = status;
        RefreshUi();
    }

    private void RunAsync(Func<Task<bool>> action, string pendingStatus, bool surfaceFailure = false)
    {
        SetLocalStatus(pendingStatus);
        var generation = Volatile.Read(ref _statusGeneration);
        _ = RunAndClearPendingAsync(action, generation, surfaceFailure);
    }

    private async Task RunAndClearPendingAsync(Func<Task<bool>> action, int generation, bool surfaceFailure)
    {
        try
        {
            var succeeded = await action();
            // 未连接等场景会直接返回 false 且不触发 StatusChanged，
            // 必须清除等待文案并回落到 _mqtt.Status，避免界面永久停在 "Connecting..."。
            if (Volatile.Read(ref _statusGeneration) == generation)
            {
                if (!succeeded && surfaceFailure)
                {
                    // 连接失败终态以通道的 Error 详情为准；若通道未给出 Error，则补一个可见错误，
                    // 避免状态区停留在 "Connecting..." 或空白。
                    var channelStatus = _mqtt.Status;
                    SetLocalStatus(ViewHelpers.StatusText(
                        channelStatus.StartsWith("Error:", StringComparison.Ordinal)
                            ? channelStatus
                            : "Error: MQTT connect failed"));
                }
                else
                {
                    _localStatus = null;
                    RefreshUi();
                }
            }
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _statusGeneration) == generation)
                SetLocalStatus(ViewHelpers.StatusText($"Error: {ex.Message}"));
        }
    }
}
