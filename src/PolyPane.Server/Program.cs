using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Team;
using PolyPane.Server;

// Read-only team service: the desktop pushes one snapshot per project and the server keeps the
// newest one in PostgreSQL (or in memory when no database is configured).

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("POLYPANE_TEAM_URLS") ?? "http://localhost:5290");
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

var database = Environment.GetEnvironmentVariable("POLYPANE_TEAM_DATABASE");
var storeKind = string.IsNullOrWhiteSpace(database) ? "memory" : "postgres";
ITeamStore store = storeKind == "postgres"
    ? PostgresTeamStore.Create(database!)
    : new InMemoryTeamStore();
builder.Services.AddSingleton(store);

var app = builder.Build();
var token = Environment.GetEnvironmentVariable("POLYPANE_TEAM_TOKEN");

app.MapGet("/health", () => Results.Json(new { status = "ok", store = storeKind, auth = token is null ? "open" : "token" }));

app.MapGet("/api/projects", async (ITeamStore teamStore, CancellationToken cancellationToken) =>
{
    var projects = await teamStore.ListAsync(cancellationToken).ConfigureAwait(false);
    return Results.Ok(projects);
});

app.MapGet("/api/projects/{projectId}", async (
    string projectId,
    ITeamStore teamStore,
    CancellationToken cancellationToken) =>
{
    var snapshot = await teamStore.GetAsync(projectId, cancellationToken).ConfigureAwait(false);
    return snapshot is null
        ? Results.NotFound(new { error = "Unknown project." })
        : Results.Ok(snapshot);
});

app.MapPost("/api/projects/{projectId}/snapshots", async (
    string projectId,
    TeamSnapshot snapshot,
    HttpRequest request,
    ITeamStore teamStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    if (!string.Equals(projectId, snapshot.ProjectId, StringComparison.Ordinal))
    {
        return Results.BadRequest(new { error = "The route project id and the snapshot project id differ." });
    }

    if (snapshot.Version != TeamSnapshot.CurrentVersion)
    {
        return Results.BadRequest(new { error = $"Unsupported snapshot version {snapshot.Version}." });
    }

    var summary = await teamStore.UpsertAsync(snapshot, cancellationToken).ConfigureAwait(false);
    return Results.Ok(summary);
});

app.Logger.LogInformation(
    "PolyPane team service starting: store={Store}, auth={Auth}",
    storeKind,
    token is null ? "open" : "token");
app.Run();

/// <summary>Optional shared token; when unset the service is meant for local trials only.</summary>
internal static class TeamAuth
{
    public static bool IsAllowed(HttpRequest request, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return true;
        }

        var header = request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(header[prefix.Length..].Trim()),
            Encoding.UTF8.GetBytes(token));
    }
}
