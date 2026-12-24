using System.Net;
using System.Text;
using PolyPane.Core.Traceability.Relay;

// Minimal relay: a local HTTP receiver that verifies Feishu/GitLab webhooks and stores
// them in .polypane/trace/relay-events.json. It does not call either API and does not
// run in the background of the desktop app.

var root = Environment.GetEnvironmentVariable("POLYPANE_RELAY_ROOT");
if (string.IsNullOrWhiteSpace(root))
{
    root = Directory.GetCurrentDirectory();
}

var portText = Environment.GetEnvironmentVariable("POLYPANE_RELAY_PORT");
var port = int.TryParse(portText, out var parsedPort) && parsedPort > 0 ? parsedPort : 5280;

var options = new RelayOptions
{
    ProjectRoot = Path.GetFullPath(root),
    FeishuEncryptKey = Environment.GetEnvironmentVariable("POLYPANE_FEISHU_ENCRYPT_KEY"),
    GitLabToken = Environment.GetEnvironmentVariable("POLYPANE_GITLAB_WEBHOOK_TOKEN")
};

var endpoint = new RelayEndpoint(options);
using var listener = new HttpListener();
listener.Prefixes.Add($"http://localhost:{port}/");
listener.Start();
Console.WriteLine($"PolyPane relay listening on http://localhost:{port}/");
Console.WriteLine($"  project root: {options.ProjectRoot}");
Console.WriteLine($"  Feishu signature: {(string.IsNullOrEmpty(options.FeishuEncryptKey) ? "not enforced" : "required")}");
Console.WriteLine($"  GitLab token: {(string.IsNullOrEmpty(options.GitLabToken) ? "not enforced" : "required")}");

while (true)
{
    var context = await listener.GetContextAsync().ConfigureAwait(false);
    _ = Task.Run(() => HandleAsync(context));
}

async Task HandleAsync(HttpListenerContext context)
{
    try
    {
        var request = context.Request;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in request.Headers.AllKeys)
        {
            if (name is not null)
            {
                headers[name] = request.Headers[name] ?? string.Empty;
            }
        }

        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync().ConfigureAwait(false);

        var response = await endpoint.HandleAsync(new RelayRequest(
            request.HttpMethod,
            request.Url?.AbsolutePath ?? "/",
            headers,
            body)).ConfigureAwait(false);

        var bytes = Encoding.UTF8.GetBytes(response.Body);
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = response.ContentType;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        Console.WriteLine($"{request.HttpMethod} {request.Url?.AbsolutePath} -> {response.Status}");
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"{exception.GetType().Name}: {exception.Message}");
        context.Response.StatusCode = 500;
    }
    finally
    {
        context.Response.Close();
    }
}
