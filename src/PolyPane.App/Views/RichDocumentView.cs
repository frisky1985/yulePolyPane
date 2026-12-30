using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PolyPane.App.Services;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Views;

/// <summary>
/// Hosts the opt-in Rich mode: one native WebView showing the document as an
/// editable HTML surface. Every edit travels back as the source range of a single
/// block, so saving goes through the same guarded block path as the inline editor.
/// </summary>
public sealed class RichDocumentView : Border
{
    private NativeWebView? _webView;
    private string _pendingHtml = string.Empty;
    private bool _attached;
    private string _markdown = string.Empty;
    private string _imageBaseDir = string.Empty;
    private Func<MarkdownBlock, string, Task<string?>>? _saveBlock;
    private Func<Task<string?>>? _pickImage;
    private Action<string>? _report;

    public RichDocumentView()
    {
        BorderThickness = default;
        MinHeight = 220;
        Padding = default;
    }

    public void Render(
        string markdown,
        int focusLine,
        string imageBaseDir,
        Func<MarkdownBlock, string, Task<string?>>? saveBlock,
        Func<Task<string?>>? pickImage,
        Action<string>? report)
    {
        _markdown = markdown;
        _imageBaseDir = imageBaseDir ?? string.Empty;
        _saveBlock = saveBlock;
        _pickImage = pickImage;
        _report = report;

        if (!WebViewSupport.IsAvailable)
        {
            ShowFallback();
            return;
        }

        _pendingHtml = RichDocumentHtml.Build(markdown, _imageBaseDir, focusLine);
        EnsureWebView();
        if (_attached)
        {
            Navigate();
        }
    }

    /// <summary>
    /// The native adapter only exists once the control is attached, so navigation waits
    /// for that instead of being dropped when the mode is switched during layout.
    /// </summary>
    private void Navigate()
    {
        if (_webView is null || _pendingHtml.Length == 0)
        {
            return;
        }

        _webView.NavigateToString(_pendingHtml);
    }

    private void EnsureWebView()
    {
        if (_webView is not null)
        {
            return;
        }

        var webView = new NativeWebView
        {
            MinHeight = 260,
            Height = 360,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        webView.WebMessageReceived += OnWebMessageReceived;
        webView.AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            Navigate();
        };
        webView.DetachedFromVisualTree += (_, _) => _attached = false;
        _webView = webView;
        Child = webView;
    }

    private void ShowFallback()
    {
        _webView = null;
        _attached = false;
        _pendingHtml = string.Empty;
        Child = new TextBlock
        {
            Text = "Rich editing needs the native WebView, which PolyPane ships on Windows and macOS. " +
                   "Use Rendered, Module or Source on this platform.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(10)
        };
    }

    private async void OnWebMessageReceived(object? sender, WebMessageReceivedEventArgs e)
    {
        try
        {
            await HandleMessageAsync(e.Body);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _report?.Invoke($"The editor sent a message PolyPane could not read: {exception.Message}");
        }
    }

    private async Task HandleMessageAsync(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("type", out var type) || type.GetString() is not { } kind)
        {
            return;
        }

        switch (kind)
        {
            case "status":
                if (root.TryGetProperty("text", out var text))
                {
                    _report?.Invoke(text.GetString() ?? string.Empty);
                }

                return;
            case "save":
                await SaveBlockAsync(root);
                return;
            case "pickImage":
                await InsertImageAsync();
                return;
        }
    }

    private async Task SaveBlockAsync(JsonElement message)
    {
        if (_saveBlock is null)
        {
            return;
        }

        var start = message.GetProperty("start").GetInt32();
        var length = message.GetProperty("length").GetInt32();
        var prefix = message.TryGetProperty("prefix", out var prefixElement) ? prefixElement.GetString() ?? string.Empty : string.Empty;
        var html = message.TryGetProperty("html", out var htmlElement) ? htmlElement.GetString() ?? string.Empty : string.Empty;
        var block = MarkdownBlockEditor
            .ReadBlocks(_markdown)
            .FirstOrDefault(candidate => candidate.Start == start && candidate.Length == length);
        if (block is null)
        {
            _report?.Invoke("That block no longer matches the document; reload it before editing.");
            return;
        }

        var body = MarkdownHtmlBridge.ToMarkdown(html);
        if (body.Length == 0)
        {
            _report?.Invoke("An edited block cannot be empty.");
            return;
        }

        // Headings and list items are single lines, so a stray line break becomes a space.
        var updated = prefix.Length == 0 ? body : prefix + body.Replace('\n', ' ');
        if (await _saveBlock(block, updated) is { } error)
        {
            _report?.Invoke(error);
        }
    }

    private async Task InsertImageAsync()
    {
        if (_pickImage is null || _webView is null)
        {
            return;
        }

        var path = await _pickImage();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var display = RichDocumentHtml.ReadImageDataUri(path, _imageBaseDir) ?? path;
        var script =
            $"window.polyPaneInsertImage({JsonSerializer.Serialize(display)}, {JsonSerializer.Serialize(path)})";
        try
        {
            await _webView.InvokeScript(script);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            _report?.Invoke($"The image could not be inserted: {exception.Message}");
        }
    }
}
