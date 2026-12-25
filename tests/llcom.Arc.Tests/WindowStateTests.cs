using AwAUI;
using AwAUI.Platform;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

public class WindowStateTests
{
    [Fact]
    public void RestoreSize_FallsBackToDefault_WhenNothingSaved()
    {
        var size = WindowStateService.GetRestoreSize(new Settings());

        Assert.Equal(WindowStateService.DefaultWidth, size.Width);
        Assert.Equal(WindowStateService.DefaultHeight, size.Height);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-100, 500)]
    [InlineData(900, 0)]
    [InlineData(double.NaN, 720)]
    [InlineData(1100, double.PositiveInfinity)]
    [InlineData(1, 1)]
    [InlineData(99999, 99999)]
    public void RestoreSize_FallsBackToDefault_ForInvalidValues(double width, double height)
    {
        var settings = new Settings { windowWidth = width, windowHeight = height };

        var size = WindowStateService.GetRestoreSize(settings);

        Assert.Equal(WindowStateService.DefaultWidth, size.Width);
        Assert.Equal(WindowStateService.DefaultHeight, size.Height);
    }

    [Fact]
    public void RestoreSize_UsesSavedValues_WhenValid()
    {
        var settings = new Settings { windowWidth = 1366, windowHeight = 768 };

        var size = WindowStateService.GetRestoreSize(settings);

        Assert.Equal(1366, size.Width);
        Assert.Equal(768, size.Height);
    }

    [Fact]
    public void RestorePosition_IsNull_WhenNothingSaved()
    {
        Assert.Null(WindowStateService.GetRestorePosition(new Settings()));
    }

    [Theory]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.NegativeInfinity)]
    [InlineData(1000000, 100)]
    public void RestorePosition_IsNull_ForInvalidValues(double left, double top)
    {
        var settings = new Settings { windowLeft = left, windowTop = top };

        Assert.Null(WindowStateService.GetRestorePosition(settings));
    }

    [Fact]
    public void RestorePosition_UsesSavedValues_WhenValid()
    {
        var settings = new Settings { windowLeft = 120.5, windowTop = 80.25 };

        var position = WindowStateService.GetRestorePosition(settings);

        Assert.NotNull(position);
        Assert.Equal(120.5f, position.Value.X);
        Assert.Equal(80.25f, position.Value.Y);
    }

    [Fact]
    public void TryUpdatePlacement_StoresValidValues()
    {
        var settings = new Settings();

        var ok = WindowStateService.TryUpdatePlacement(settings, 42, 36, 1280, 800);

        Assert.True(ok);
        Assert.Equal(42, settings.windowLeft);
        Assert.Equal(36, settings.windowTop);
        Assert.Equal(1280, settings.windowWidth);
        Assert.Equal(800, settings.windowHeight);
    }

    [Theory]
    [InlineData(double.NaN, 10, 900, 600)]
    [InlineData(10, double.PositiveInfinity, 900, 600)]
    [InlineData(10, 10, 0, 600)]
    [InlineData(10, 10, 900, -1)]
    public void TryUpdatePlacement_LeavesSettingsUnchanged_ForInvalidValues(
        double left, double top, double width, double height)
    {
        var settings = new Settings();

        var ok = WindowStateService.TryUpdatePlacement(settings, left, top, width, height);

        Assert.False(ok);
        Assert.Equal(0, settings.windowLeft);
        Assert.Equal(0, settings.windowTop);
        Assert.Equal(0, settings.windowWidth);
        Assert.Equal(0, settings.windowHeight);
    }

    [Fact]
    public void RestorePlacement_OffScreenAfterMonitorDisconnect_FallsBackToCenterScreen()
    {
        var settings = new Settings
        {
            windowLeft = 2500, windowTop = 300, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(new Screen("primary", new Rect(0, 0, 1920, 1080),
            new Rect(0, 0, 1920, 1040), 1.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(WindowStartupLocation.CenterScreen, placement.StartupLocation);
        Assert.Null(placement.Position);
        Assert.Equal(1100, placement.Size.Width);
        Assert.Equal(720, placement.Size.Height);
    }

    [Fact]
    public void RestorePlacement_InsufficientOverlap_FallsBackToCenterScreen()
    {
        var settings = new Settings
        {
            windowLeft = 1850, windowTop = 0, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(new Screen("primary", new Rect(0, 0, 1920, 1080),
            new Rect(0, 0, 1920, 1040), 1.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(WindowStartupLocation.CenterScreen, placement.StartupLocation);
        Assert.Null(placement.Position);
    }

    [Fact]
    public void RestorePlacement_UsesSavedScreen_AndClampsIntoWorkingArea()
    {
        var settings = new Settings
        {
            windowLeft = 2100, windowTop = 80, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(
            new Screen("primary", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 1.0, true),
            new Screen("secondary", new Rect(1920, 0, 1280, 800), new Rect(1920, 0, 1280, 760), 1.0, false));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(WindowStartupLocation.Manual, placement.StartupLocation);
        Assert.Equal(new AwAUI.Point(2100, 40), placement.Position);
        Assert.Equal(1100, placement.Size.Width);
        Assert.Equal(720, placement.Size.Height);
    }

    [Fact]
    public void RestorePlacement_ClampsSizeToLogicalWorkingArea_OnHighDpi()
    {
        // 后端已按 Scaling=2 将 WorkingArea 折算为逻辑坐标 960x520；
        // 保存的 1100x720 超出逻辑工作区，需夹取尺寸并保持在屏幕内。
        var settings = new Settings
        {
            windowLeft = 10, windowTop = 10, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(new Screen("hidpi", new Rect(0, 0, 960, 540),
            new Rect(0, 0, 960, 520), 2.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(WindowStartupLocation.Manual, placement.StartupLocation);
        Assert.Equal(new AwAUI.Size(960, 520), placement.Size);
        Assert.Equal(new AwAUI.Point(0, 0), placement.Position);
    }

    [Fact]
    public void RestorePlacement_NormalizesPhysicalPixelWorkingAreaByScaling()
    {
        // 自定义后端若仍返回物理像素 WorkingArea，需按 Scaling 换算为逻辑坐标再夹取。
        var settings = new Settings
        {
            windowLeft = 10, windowTop = 10, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(new Screen("hidpi-raw", new Rect(0, 0, 960, 540),
            new Rect(0, 0, 1920, 1040), 2.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(new AwAUI.Size(960, 520), placement.Size);
        Assert.Equal(new AwAUI.Point(0, 0), placement.Position);
    }

    [Fact]
    public void RestorePlacement_ClampsToWorkingArea_WhenSmallerThanMainMinimum()
    {
        var settings = new Settings
        {
            windowLeft = 100, windowTop = 100, windowWidth = 1100, windowHeight = 720,
        };
        var screens = new FakeScreens(new Screen("small", new Rect(0, 0, 640, 480),
            new Rect(0, 0, 640, 480), 1.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(settings, screens);

        Assert.Equal(WindowStartupLocation.Manual, placement.StartupLocation);
        Assert.Equal(new AwAUI.Size(640, 480), placement.Size);
        Assert.Equal(new AwAUI.Point(0, 0), placement.Position);
    }

    [Fact]
    public void RestorePlacement_NeverSaved_ReturnsCenterScreenWithDefaultSize()
    {
        var screens = new FakeScreens(new Screen("primary", new Rect(0, 0, 1920, 1080),
            new Rect(0, 0, 1920, 1040), 1.0, true));

        var placement = WindowStateService.ResolveRestorePlacement(new Settings(), screens);

        Assert.Equal(WindowStartupLocation.CenterScreen, placement.StartupLocation);
        Assert.Null(placement.Position);
        Assert.Equal(WindowStateService.DefaultWidth, placement.Size.Width);
        Assert.Equal(WindowStateService.DefaultHeight, placement.Size.Height);
    }

    [Fact]
    public void RestorePlacement_WithoutScreenSupport_PreservesLegacyPosition()
    {
        var settings = new Settings
        {
            windowLeft = 120.5, windowTop = 80.25, windowWidth = 1366, windowHeight = 768,
        };

        var placement = WindowStateService.ResolveRestorePlacement(settings, null);

        Assert.Equal(WindowStartupLocation.Manual, placement.StartupLocation);
        Assert.Equal(new AwAUI.Point(120.5f, 80.25f), placement.Position);
        Assert.Equal(new AwAUI.Size(1366, 768), placement.Size);
    }

    private sealed class FakeScreens(params Screen[] screens) : Screens
    {
        public override bool IsSupported => true;
        public override IReadOnlyList<Screen> All => screens;
        public override Screen Primary => screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
    }
}
