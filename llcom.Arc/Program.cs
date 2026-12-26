using AwAUI.Desktop;
using AwAUI.Themes.Fluent;
using Llcom.Arc;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

// CLI 自检参数不参与单实例保护，也不创建/清理 lock，避免影响正在运行的 GUI 实例。
if (!args.Contains("--check"))
{
    if (!Global.TryAcquireSingleInstanceLock(out var lockError))
    {
        if (lockError != null)
        {
            Console.Error.WriteLine($"LLCOM 无法启动：{lockError}");
            Console.Error.WriteLine($"用户配置目录：{Global.ProfilePath}（可通过 {ProfilePathResolver.ProfilePathEnvironmentVariable} 指定可写目录）");
            Console.Error.WriteLine($"LLCOM cannot start: {lockError}");
            Console.Error.WriteLine($"User profile directory: {Global.ProfilePath} (set {ProfilePathResolver.ProfilePathEnvironmentVariable} to a writable directory)");
            return 1;
        }

        Console.Error.WriteLine("LLCOM 已在运行：不支持同文件夹多开，请先关闭已运行的实例。");
        Console.Error.WriteLine("LLCOM is already running from this folder. Close the existing instance before starting another one.");
        return 1;
    }

    // 兜底：窗口关闭事件未触发的退出路径也清理 lock。
    AppDomain.CurrentDomain.ProcessExit += (_, _) => Global.ReleaseSingleInstanceLock();
}

if (args.Contains("--check"))
{
    Console.WriteLine(PlatformInfo.RuntimeDescription);
    Console.WriteLine(PlatformInfo.CheckDiagnostics());
    Console.WriteLine($"ContentRoot: {Global.ContentRoot}");
    Console.WriteLine($"Serial ports: {string.Join(", ", new SerialPortCatalog().ListPorts())}");
    var luaDescription = LuaRuntimeCheck.Describe(out var luaOk);
    Console.WriteLine(luaDescription);
    using var network = new NetworkChannel(NetworkChannelKind.TcpClient);
    Console.WriteLine($"Network channel: {network.Status}");
    // 真实初始化 libusb 并枚举设备：只检查 UsbChannel.Status 会漏掉原生库缺失（假阳性）。
    var usbProbe = UsbChannel.ProbeNativeLibrary();
    Console.WriteLine($"USB channel: {usbProbe.Status}");
    var failed = false;
    if (!luaOk)
    {
        Console.Error.WriteLine("LLCOM --check failed: Lua runtime or required resources are unavailable (see 'Lua runtime: unavailable' above).");
        failed = true;
    }
    if (!usbProbe.Ok)
    {
        Console.Error.WriteLine($"LLCOM --check failed: USB native library unavailable: {usbProbe.Diagnostic}");
        failed = true;
    }
    return failed ? 1 : 0;
}

// Arc 主题接管外观后，AwAUI 不会自动套用 Fluent 基础样式（AppBuilder.ApplyDefaultTheme 仅在
// AppTheme.Current 为 null 时套用），而 aw-checkbox / aw-textbox / aw-radio-button 等基础控件样式
// 只存在于 fluent.css 中，结果 CheckBox 指示器没有尺寸、复选框不可见也无法勾选。
// 这里显式启用 Fluent 基础样式（幂等），Arc 主题仍负责 token 与 Arc 组件外观。
return AwAppBuilder.Create()
    .ConfigureHost((host, _) => host.UseFluentTheme())
    .Run<LlcomArcApp>(args);
