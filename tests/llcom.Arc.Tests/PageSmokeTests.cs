using System.Reflection;
using AwAUI.UI;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

public class PageSmokeTests
{
    public static IEnumerable<object[]> Pages => new[]
    {
        typeof(Llcom.Arc.MainPage),
        typeof(SerialPage),
        typeof(SendPage),
        typeof(QuickSendPage),
        typeof(DataPage),
        typeof(LogPage),
        typeof(NetworkPage),
        typeof(MqttPage),
        typeof(UsbPage),
        typeof(LuaPage),
        typeof(ConvertPage),
        typeof(EncodingFixPage),
        typeof(PlotPage),
        typeof(OnlineScriptsPage),
        typeof(AboutPage),
        typeof(SettingsPage),
    }.Select(type => new object[] { type });

    [Theory]
    [MemberData(nameof(Pages))]
    public void Page_BuildReturnsNode(Type pageType)
    {
        var page = Activator.CreateInstance(pageType);
        Assert.NotNull(page);
        Assert.IsAssignableFrom<Component>(page);

        var build = typeof(Component).GetMethod(
            "Build",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(build);

        var node = build!.Invoke(page, null);
        Assert.NotNull(node);
    }
}
