using System.Net;
using System.Net.Http.Json;
using PolyPane.Core.Team;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TeamSnapshotTests
{
    [Fact]
    public async Task Snapshot_copies_the_counts_and_status_the_desktop_shows()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var report = TraceAssurance.Assess(graph);

        var snapshot = TeamSnapshotBuilder.Build(
            "power-window",
            "Power window",
            "abc1234def",
            "BL-2026-12-20",
            graph,
            report,
            documentCount: 2,
            DateTimeOffset.UnixEpoch);

        Assert.Equal("power-window", snapshot.ProjectId);
        Assert.Equal(graph.Nodes.Count, snapshot.Counts.Nodes);
        Assert.Equal(graph.Relations.Count, snapshot.Counts.Relations);
        Assert.Equal(report.GapCount, snapshot.Counts.Gaps);
        Assert.Equal(report.SuspectCount, snapshot.Counts.Suspects);
        Assert.Equal(2, snapshot.Counts.Documents);
        Assert.Equal(report.Status.ToString(), snapshot.Status);
        Assert.Equal(TeamSnapshot.CurrentVersion, snapshot.Version);
    }

    [Fact]
    public void Project_ids_are_lowercased_and_url_safe()
    {
        Assert.Equal("power-window", TeamSnapshotBuilder.SuggestProjectId("/tmp/Power-Window/"));
        Assert.Equal("my-project--2", TeamSnapshotBuilder.SuggestProjectId("/tmp/My Project (2)"));
        Assert.Equal("project", TeamSnapshotBuilder.SuggestProjectId("/"));
    }

    [Fact]
    public async Task In_memory_store_keeps_the_newest_snapshot_per_project()
    {
        var store = new InMemoryTeamStore();
        await store.UpsertAsync(Snapshot("a", "one", 1, DateTimeOffset.UnixEpoch));
        await store.UpsertAsync(Snapshot("a", "two", 5, DateTimeOffset.UnixEpoch.AddMinutes(1)));
        await store.UpsertAsync(Snapshot("b", "other", 3, DateTimeOffset.UnixEpoch.AddMinutes(2)));

        var projects = await store.ListAsync();
        var stored = await store.GetAsync("a");

        Assert.Equal(["b", "a"], projects.Select(project => project.ProjectId));
        Assert.NotNull(stored);
        Assert.Equal("two", stored!.Revision);
        Assert.Equal(5, stored.Counts.Nodes);
    }

    private static TeamSnapshot Snapshot(string id, string revision, int nodes, DateTimeOffset pushedAt) => new()
    {
        ProjectId = id,
        Name = id,
        Revision = revision,
        Status = "Ready",
        PushedAt = pushedAt,
        Counts = new TeamCounts { Nodes = nodes }
    };
}

public sealed class TeamServerClientTests
{
    [Fact]
    public async Task Push_posts_the_snapshot_with_the_bearer_token()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"projectId":"demo"}""");
        using var client = new TeamServerClient(
            new HttpClient(handler),
            new Uri("http://team.local:5290/"),
            "secret-token");

        var result = await client.PushAsync(Snapshot("demo", "abcdef123456"));

        Assert.True(result.Success);
        Assert.Contains("abcdef12", result.Message, StringComparison.Ordinal);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://team.local:5290/api/projects/demo/snapshots", request.Uri);
        Assert.Equal("Bearer secret-token", request.Authorization);
        Assert.Contains("\"projectId\": \"demo\"", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Push_reports_server_errors_without_throwing()
    {
        var handler = new RecordingHandler(HttpStatusCode.Unauthorized, """{"error":"bad token"}""");
        using var client = new TeamServerClient(new HttpClient(handler), new Uri("http://team.local:5290/"));

        var result = await client.PushAsync(Snapshot("demo", "abc"));

        Assert.False(result.Success);
        Assert.Contains("401", result.Message, StringComparison.Ordinal);
        Assert.Contains("bad token", result.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task List_reads_the_project_summaries()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """
            [{"projectId":"demo","name":"Demo","revision":"abc","status":"Ready",
              "pushedAt":"2026-12-25T02:00:00+00:00","counts":{"nodes":3,"relations":2,"gaps":1,"suspects":0,"documents":0}}]
            """);
        using var client = new TeamServerClient(new HttpClient(handler), new Uri("http://team.local:5290/"));

        var projects = await client.ListAsync();

        var project = Assert.Single(projects);
        Assert.Equal("demo", project.ProjectId);
        Assert.Equal(3, project.Counts.Nodes);
        Assert.Equal("http://team.local:5290/api/projects", Assert.Single(handler.Requests).Uri);
    }

    private static TeamSnapshot Snapshot(string id, string revision) => new()
    {
        ProjectId = id,
        Name = id,
        Revision = revision,
        Status = "Ready",
        PushedAt = DateTimeOffset.UnixEpoch,
        Counts = new TeamCounts { Nodes = 12 }
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public RecordingHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public List<(HttpMethod Method, string Uri, string Authorization, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString() ?? string.Empty,
                body));
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
