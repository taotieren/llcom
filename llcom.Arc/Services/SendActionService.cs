namespace Llcom.Arc.Services;

/// <summary>
/// 全局发送快捷键动作。避免把键盘事件绑定到某个具体页面。
/// </summary>
public static class SendActionService
{
    public static event Action? SendRequested;

    public static void RequestSend() => SendRequested?.Invoke();
}
