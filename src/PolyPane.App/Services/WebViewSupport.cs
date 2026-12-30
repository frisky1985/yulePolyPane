namespace PolyPane.App.Services;

/// <summary>
/// The Rich document mode hosts Avalonia's <c>NativeWebView</c>, which ships a
/// WebView2 backend on Windows and WKWebView on macOS but no embedded Linux
/// backend. Everywhere else the mode stays hidden and the existing rendered
/// editor keeps working, so the shell never depends on a native browser.
/// </summary>
public static class WebViewSupport
{
    public static bool IsAvailable { get; } = Detect();

    private static bool Detect()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("POLYPANE_DISABLE_WEBVIEW"), "1", StringComparison.Ordinal))
        {
            return false;
        }

        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    }
}
