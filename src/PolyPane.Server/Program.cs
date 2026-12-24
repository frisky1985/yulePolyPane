using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PolyPane.Core.Team;
using PolyPane.Server;

// Read-only team service: the desktop pushes one snapshot per project and the server keeps the
// newest one in PostgreSQL (or in memory when no database is configured). Approval requests add
// a four-eyes gate on top of the same token.

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("POLYPANE_TEAM_URLS") ?? "http://localhost:5290");
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var database = Environment.GetEnvironmentVariable("POLYPANE_TEAM_DATABASE");
var storeKind = string.IsNullOrWhiteSpace(database) ? "memory" : "postgres";
ITeamStore store = storeKind == "postgres"
    ? PostgresTeamStore.Create(database!)
    : new InMemoryTeamStore();
IApprovalStore approvals = storeKind == "postgres"
    ? PostgresApprovalStore.Create(database!)
    : new InMemoryApprovalStore();
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(approvals);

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

    if (!TeamPermissions.CanPushSnapshot(TeamAuth.RoleOf(request)))
    {
        return Results.Json(new { error = "The viewer role cannot push snapshots." }, statusCode: 403);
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

app.MapGet("/api/approvals", async (
    string? projectId,
    string? state,
    HttpRequest request,
    IApprovalStore approvalStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    ApprovalState? filter = null;
    if (!string.IsNullOrWhiteSpace(state))
    {
        if (!Enum.TryParse<ApprovalState>(state, ignoreCase: true, out var parsed))
        {
            return Results.BadRequest(new { error = $"Unknown approval state '{state}'." });
        }

        filter = parsed;
    }

    var requests = await approvalStore
        .ListAsync(projectId, filter, cancellationToken)
        .ConfigureAwait(false);
    return Results.Ok(requests);
});

app.MapGet("/api/approvals/{id}", async (
    string id,
    HttpRequest request,
    IApprovalStore approvalStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    var stored = await approvalStore.GetAsync(id, cancellationToken).ConfigureAwait(false);
    return stored is null
        ? Results.NotFound(new { error = "Unknown approval request." })
        : Results.Ok(stored);
});

app.MapPost("/api/approvals", async (
    ApprovalSubmission submission,
    HttpRequest request,
    IApprovalStore approvalStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    var role = TeamAuth.RoleOf(request);
    if (!TeamPermissions.CanSubmitApproval(role))
    {
        return Results.Json(new { error = "The viewer role cannot submit approvals." }, statusCode: 403);
    }

    var now = DateTimeOffset.UtcNow;
    var draft = ApprovalRequest.CreateDraft(submission, now);
    var transition = ApprovalWorkflow.Submit(draft, role, now);
    if (!transition.Success)
    {
        return Results.BadRequest(new { error = transition.Message });
    }

    var stored = await approvalStore.AddAsync(transition.Request!, cancellationToken).ConfigureAwait(false);
    return Results.Created($"/api/approvals/{stored.Id}", stored);
});

app.MapPost("/api/approvals/{id}/decide", async (
    string id,
    ApprovalDecision decision,
    HttpRequest request,
    IApprovalStore approvalStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    var existing = await approvalStore.GetAsync(id, cancellationToken).ConfigureAwait(false);
    if (existing is null)
    {
        return Results.NotFound(new { error = "Unknown approval request." });
    }

    var transition = ApprovalWorkflow.Decide(
        existing,
        TeamAuth.RoleOf(request),
        decision,
        DateTimeOffset.UtcNow);
    if (!transition.Success)
    {
        return Results.BadRequest(new { error = transition.Message });
    }

    var updated = await approvalStore
        .TryUpdateAsync(transition.Request!, existing.State, cancellationToken)
        .ConfigureAwait(false);
    return updated
        ? Results.Ok(transition.Request)
        : Results.Conflict(new { error = "The request changed while you were deciding it." });
});

app.MapPost("/api/approvals/{id}/withdraw", async (
    string id,
    ApprovalWithdrawal withdrawal,
    HttpRequest request,
    IApprovalStore approvalStore,
    CancellationToken cancellationToken) =>
{
    if (!TeamAuth.IsAllowed(request, token))
    {
        return Results.Json(new { error = "Missing or invalid team token." }, statusCode: 401);
    }

    var existing = await approvalStore.GetAsync(id, cancellationToken).ConfigureAwait(false);
    if (existing is null)
    {
        return Results.NotFound(new { error = "Unknown approval request." });
    }

    var transition = ApprovalWorkflow.Withdraw(existing, withdrawal.Actor, DateTimeOffset.UtcNow);
    if (!transition.Success)
    {
        return Results.BadRequest(new { error = transition.Message });
    }

    var updated = await approvalStore
        .TryUpdateAsync(transition.Request!, existing.State, cancellationToken)
        .ConfigureAwait(false);
    return updated
        ? Results.Ok(transition.Request)
        : Results.Conflict(new { error = "The request changed while you were withdrawing it." });
});

app.Logger.LogInformation(
    "PolyPane team service starting: store={Store}, auth={Auth}",
    storeKind,
    token is null ? "open" : "token");
app.Run();

/// <summary>Optional shared token; when unset the service is meant for local trials only.</summary>
internal static class TeamAuth
{
    public static TeamRole RoleOf(HttpRequest request) =>
        TeamRoles.Parse(request.Headers[TeamRoles.HeaderName].ToString());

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
