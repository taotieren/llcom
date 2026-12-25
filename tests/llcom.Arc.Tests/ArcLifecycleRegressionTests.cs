using System.Collections;
using System.Reflection;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 第三轮生命周期/对齐改动的低成本回归测试（无硬件/网络依赖，优先公开 API，必要时反射）。
/// 涉及 DeviceState.Shared / 静态通道集合 / 共享通道事件的用例均在 finally 中还原并清理状态。
/// </summary>
public sealed class ArcLifecycleRegressionTests
{
    [Fact]
    public void DeviceState_PointsChanged_SingleBatchAndClearBroadcasts()
    {
        var state = DeviceState.Shared;
        var changed = 0;
        var pointsChanged = 0;
        EventHandler onChanged = (_, _) => changed++;
        EventHandler onPoints = (_, _) => pointsChanged++;

        try
        {
            ResetPlotNotify(state);
            state.Clear();
            state.ClearPoints();
            state.Changed += onChanged;
            state.PointsChanged += onPoints;

            // 单点 AddPoint 同步触发 Changed / PointsChanged 各 1 次。
            LuaApis.AddPoint(1.25, 0);
            Assert.Equal(1, changed);
            Assert.Equal(1, pointsChanged);
            Assert.Single(state.Points);
            Assert.Equal(1.25, state.Points[0].N);

            // 1000 点合并广播：事件次数远小于点数，且 Changed 与 PointsChanged 一一对应。
            for (var i = 0; i < 1000; i++)
                LuaApis.AddPoint(i, i % 2);
            Assert.Equal(1000, state.Points.Count);
            Assert.Equal(999, state.Points[999].N);
            Assert.Equal(changed, pointsChanged);
            Assert.InRange(changed, 1, 3);

            // ClearPoints 取消挂起的尾沿定时器并立即广播一次，且只清曲线点。
            var beforeClearPoints = changed;
            state.ClearPoints();
            Assert.Empty(state.Points);
            Assert.Equal(beforeClearPoints + 1, changed);
            Assert.Equal(beforeClearPoints + 1, pointsChanged);
            Assert.False(PlotNotifyPending(state));

            state.Add("regression entry");
            LuaApis.AddPoint(9.5, 3);
            var beforeClear = changed;
            var beforeClearPointsForClear = pointsChanged;
            state.Clear();
            Assert.Empty(state.Entries);
            Assert.Empty(state.Traffic);
            // Clear 按旧 UI 清日志语义保留曲线点，但仍立即广播 Changed 与 PointsChanged 各 1 次。
            Assert.Single(state.Points);
            Assert.Equal(9.5, state.Points[0].N);
            Assert.Equal(beforeClear + 1, changed);
            Assert.Equal(beforeClearPointsForClear + 1, pointsChanged);
            Assert.False(PlotNotifyPending(state));
        }
        finally
        {
            state.Changed -= onChanged;
            state.PointsChanged -= onPoints;
            state.Clear();
            state.ClearPoints();
            ResetPlotNotify(state);
        }
    }

    [Fact]
    public void NetworkPage_Channels_AreStaticSharedAndLuaRegistrationIsIdempotent()
    {
        var channelsField = StaticField(typeof(NetworkPage), "_channels");
        var registeredField = StaticField(typeof(NetworkPage), "_luaChannelsRegistered");
        Assert.True(channelsField.IsStatic);
        Assert.True(registeredField.IsStatic);

        var registrations = (IDictionary)StaticField(typeof(LuaApis), "SendChannels").GetValue(null)!;
        var channels = (IDictionary)channelsField.GetValue(null)!;
        var resolve = StaticMethod(typeof(NetworkPage), "ResolveChannel");
        var kind = NetworkChannelKind.Udp;
        var hadPrevious = channels.Contains(kind);
        var previous = hadPrevious ? channels[kind] : null;
        var active = new NetworkChannel(kind);

        try
        {
            _ = new NetworkPage();
            Assert.True((bool)registeredField.GetValue(null)!);
            Assert.True(registrations.Contains("socket-client"));
            Assert.True(registrations.Contains("tcp-server"));
            Assert.True(registrations.Contains("udp-server"));
            var originalClient = registrations["socket-client"];

            // 再次切页不重复注册 Lua 通道，回调保持同一实例。
            _ = new NetworkPage();
            Assert.Same(originalClient, registrations["socket-client"]);

            // ResolveChannel 分派到共享集合中的活跃通道。
            typeof(NetworkChannel).GetProperty("IsRunning")!
                .GetSetMethod(nonPublic: true)!.Invoke(active, new object[] { true });
            channels[kind] = active;
            Assert.Same(active, resolve.Invoke(null, new object[] { kind }));
        }
        finally
        {
            if (hadPrevious) channels[kind] = previous!;
            else channels.Remove(kind);
        }
    }

    [Fact]
    public void NetworkPage_ListenIpText_SyncsWithBuildAndMissedIndexIsMinusOne()
    {
        const string customIp = "192.0.2.77";
        var ipField = InstanceField(typeof(NetworkPage), "_listenIp");
        var textField = InstanceField(typeof(NetworkPage), "_listenIpText");
        var page = new NetworkPage();
        var originalIp = ipField.GetValue(page);
        var originalText = textField.GetValue(page);

        try
        {
            ipField.SetValue(page, customIp);
            textField.SetValue(page, customIp);
            var root = Build(page);
            var listenBox = CollectNodes(root).OfType<AutoCompleteBox>().FirstOrDefault();
            Assert.NotNull(listenBox);
            Assert.Equal(customIp, StringProp(listenBox!, "Text"));
            Assert.Equal(-1, IntProp(listenBox!, "DefaultSelectedIndex"));
        }
        finally
        {
            ipField.SetValue(page, originalIp);
            textField.SetValue(page, originalText);
        }
    }

    [Fact]
    public void UsbPage_OnUnmount_UnwiresOnlyItsOwnBridgeHandler()
    {
        var field = InstanceField(typeof(UsbChannel), "DataReceived");
        var handlerField = InstanceField(typeof(UsbPage), "_bridgeHandler");
        var beforeShared = CountListeners(field, UsbChannel.Shared);
        var page = new UsbPage();
        Assert.NotNull(handlerField.GetValue(page));
        Assert.Equal(beforeShared + 1, CountListeners(field, UsbChannel.Shared));

        // Wire/Unwire 支持传入显式处理器实例，精确增删而不影响其他订阅者。
        using var channel = UsbChannel.Create();
        var custom = new EventHandler<UsbDataEventArgs>((_, _) => { });
        var unwired = false;
        try
        {
            UsbTrafficBridge.Wire(channel, custom);
            Assert.Contains(custom, (field.GetValue(channel) as Delegate)?.GetInvocationList() ?? Array.Empty<Delegate>());
            UsbTrafficBridge.Unwire(channel, custom);
            Assert.DoesNotContain(custom, (field.GetValue(channel) as Delegate)?.GetInvocationList() ?? Array.Empty<Delegate>());

            InvokeOnUnmount(page);
            unwired = true;
            Assert.Equal(beforeShared, CountListeners(field, UsbChannel.Shared));
        }
        finally
        {
            // 静态处理器相等，重复退订会误删其他页面遗留的同方法订阅，故仅退订一次。
            if (!unwired) InvokeOnUnmount(page);
        }
    }

    [Fact]
    public void MqttPage_OnMountSubscribesAndOnUnmountUnsubscribes()
    {
        var statusEvent = InstanceField(typeof(MqttChannel), "StatusChanged");
        var subsEvent = InstanceField(typeof(MqttChannel), "SubscriptionsChanged");
        var mqtt = MqttChannel.Shared;
        var statusBefore = CountListeners(statusEvent, mqtt);
        var subsBefore = CountListeners(subsEvent, mqtt);
        var page = new MqttPage();

        try
        {
            InvokeOnMount(page);
            Assert.Equal(statusBefore + 1, CountListeners(statusEvent, mqtt));
            Assert.Equal(subsBefore + 1, CountListeners(subsEvent, mqtt));
        }
        finally
        {
            InvokeOnUnmount(page);
        }

        Assert.Equal(statusBefore, CountListeners(statusEvent, mqtt));
        Assert.Equal(subsBefore, CountListeners(subsEvent, mqtt));
    }

    [Fact]
    public void SerialPortCatalog_DescribePorts_FallsBackToBareNamesOneToOne()
    {
        var input = new[] { "COM9991", "   ", "", "ttyUSB9", "COM9992" };
        var described = SerialPortCatalog.DescribePorts(input);

        Assert.Equal(new[] { "COM9991", "ttyUSB9", "COM9992" }, described.Select(p => p.Name));
        Assert.All(described, p => Assert.Equal(p.Name, p.DisplayName));
        Assert.Empty(SerialPortCatalog.DescribePorts(Array.Empty<string>()));
    }

    private static void ResetPlotNotify(DeviceState state) =>
        InstanceMethod(typeof(DeviceState), "ResetPlotNotify").Invoke(state, null);

    private static bool PlotNotifyPending(DeviceState state) =>
        (bool)InstanceField(typeof(DeviceState), "_plotNotifyPending").GetValue(state)!;

    private static int CountListeners(FieldInfo eventField, object target) =>
        (eventField.GetValue(target) as Delegate)?.GetInvocationList().Length ?? 0;

    private static void InvokeOnMount(object component) =>
        InstanceMethod(typeof(Component), "OnMount").Invoke(component, null);

    private static void InvokeOnUnmount(object component) =>
        InstanceMethod(typeof(Component), "OnUnmount").Invoke(component, null);

    private static Node Build(object component) =>
        (Node)InstanceMethod(typeof(Component), "Build").Invoke(component, null)!;

    private static List<object> CollectNodes(object node)
    {
        var collected = new List<object>();
        CollectNodes(node, collected);
        return collected;
    }

    private static void CollectNodes(object node, List<object> collected)
    {
        collected.Add(node);
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children) return;
        foreach (var child in children)
            if (child is not null) CollectNodes(child, collected);
    }

    private static string StringProp(object node, string name) =>
        (string)node.GetType().GetProperty(name)!.GetValue(node)!;

    private static int IntProp(object node, string name) =>
        (int)node.GetType().GetProperty(name)!.GetValue(node)!;

    private static FieldInfo StaticField(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"Missing static field {type.Name}.{name}");

    private static FieldInfo InstanceField(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"Missing instance field {type.Name}.{name}");

    private static MethodInfo StaticMethod(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"Missing static method {type.Name}.{name}");

    private static MethodInfo InstanceMethod(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"Missing instance method {type.Name}.{name}");
}
