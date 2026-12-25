namespace Llcom.Arc.Services;

public static class ToolNavigationService
{
    public static event EventHandler<string>? OpenToolRequested;

    public static void OpenSettings() => OpenToolRequested?.Invoke(null, "Settings");
}
