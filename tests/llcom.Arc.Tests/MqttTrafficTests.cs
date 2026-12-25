using System.Collections;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using MQTTnet;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 MQTT QoS 选择、订阅列表与收发报文进主数据区。
/// 使用 MQTTnet 内置 broker 在 loopback 上闭环，不依赖外部网络。
/// </summary>
public class MqttTrafficTests
{
    [Fact]
    public async Task SubscribePublishUnsubscribe_ApplyQosAndShowTrafficInMainArea()
    {
        var port = GetFreeTcpPort();
        var options = new MQTTnet.Server.MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(port)
            .Build();
        var factory = new MqttFactory();
        using var server = factory.CreateMqttServer(options);

        var setting = Global.setting;
        var original = (setting.mqttServer, setting.mqttPort, setting.mqttTLS, setting.mqttWs,
            setting.mqttCleanSession, setting.mqttUser, setting.mqttPassword, setting.DisableLog);
        var state = DeviceState.Shared;
        const string topic = "llcom/arc/mqtt-test";
        const int qos = 1;
        var payload = Encoding.UTF8.GetBytes("mqtt-traffic-payload");
        var rxTitle = $"MQTT → {topic}({qos})";
        var txTitle = $"MQTT ← {topic}({qos})";

        TrafficEntry? rx = null;
        TrafficEntry? tx = null;
        EventHandler handler = (_, _) =>
        {
            foreach (var entry in state.Traffic)
            {
                if (entry.Title == rxTitle && !entry.Send && entry.Data.SequenceEqual(payload))
                    rx ??= entry;
                if (entry.Title == txTitle && entry.Send && entry.Data.SequenceEqual(payload))
                    tx ??= entry;
            }
        };
        state.Changed += handler;
        try
        {
            await server.StartAsync();
            setting.mqttServer = "127.0.0.1";
            setting.mqttPort = port;
            setting.mqttTLS = false;
            setting.mqttWs = false;
            setting.mqttCleanSession = true;
            setting.mqttUser = "";
            setting.mqttPassword = "";
            setting.DisableLog = false;

            using var channel = MqttChannel.Create();
            Assert.True(await channel.ConnectAsync(), channel.Status);
            Assert.Empty(channel.Subscriptions);

            Assert.True(await channel.SubscribeAsync(topic, qos), channel.Status);
            Assert.Contains(new MqttSubscription(topic, qos), channel.Subscriptions);

            Assert.True(await channel.PublishAsync(topic, payload, qos), channel.Status);
            await WaitUntilAsync(() => rx is not null && tx is not null, TimeSpan.FromSeconds(5));

            Assert.NotNull(rx);
            Assert.NotNull(tx);
            Assert.False(rx!.Send);
            Assert.Equal(rxTitle, rx.Title);
            Assert.Equal(payload, rx.Data);
            Assert.True(tx!.Send);
            Assert.Equal(txTitle, tx.Title);
            Assert.Equal(payload, tx.Data);

            Assert.True(await channel.UnsubscribeAsync(topic), channel.Status);
            Assert.DoesNotContain(channel.Subscriptions, s => s.Topic == topic);

            await channel.DisconnectAsync();
            Assert.Empty(channel.Subscriptions);
        }
        finally
        {
            state.Changed -= handler;
            setting.mqttServer = original.mqttServer;
            setting.mqttPort = original.mqttPort;
            setting.mqttTLS = original.mqttTLS;
            setting.mqttWs = original.mqttWs;
            setting.mqttCleanSession = original.mqttCleanSession;
            setting.mqttUser = original.mqttUser;
            setting.mqttPassword = original.mqttPassword;
            setting.DisableLog = original.DisableLog;
            await server.StopAsync(factory.CreateMqttServerStopOptionsBuilder().Build());
        }
    }

    [Fact]
    public void MqttPage_Build_ExposesQosSelectorsAndSubscriptionList()
    {
        var channel = MqttChannel.Shared;
        var add = typeof(MqttChannel).GetMethod("AddSubscription", BindingFlags.Instance | BindingFlags.NonPublic);
        var clear = typeof(MqttChannel).GetMethod("ClearSubscriptions", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(add);
        Assert.NotNull(clear);

        add!.Invoke(channel, new object[] { "llcom/subscriptions", 2 });
        try
        {
            var page = new MqttPage();
            var build = typeof(Component).GetMethod(
                "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(build);

            var nodes = new List<object>();
            CollectNodes(build!.Invoke(page, null)!, nodes);

            var combos = nodes.OfType<ComboBox>().ToList();
            Assert.Equal(2, combos.Count);
            Assert.All(combos, combo =>
                Assert.Equal(new[] { "0", "1", "2" }, combo.ItemsSource?.Cast<object>()));

            var texts = new List<string>();
            foreach (var node in nodes)
            {
                foreach (var prop in node.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (prop.PropertyType == typeof(string) && prop.GetValue(node) is string value)
                        texts.Add(value);
                }
            }
            Assert.Contains(texts, t => t.Contains("llcom/subscriptions") && t.Contains("QoS 2"));
            var unsubscribeLabel = Llcom.Arc.Services.LanguageService.Instance.T("ArcUnsubscribe", "Unsubscribe");
            Assert.Contains(texts, t => t.Contains(unsubscribeLabel));
        }
        finally
        {
            clear!.Invoke(channel, null);
        }
    }

    private static void CollectNodes(object node, List<object> collected)
    {
        collected.Add(node);
        var children = node.GetType().GetProperty("Children")?.GetValue(node);
        if (children is not IEnumerable enumerable) return;
        foreach (var child in enumerable)
            if (child is not null) CollectNodes(child, collected);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.True(condition(), "Timed out waiting for MQTT traffic entries.");
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
