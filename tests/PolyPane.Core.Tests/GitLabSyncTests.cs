using System.Net;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitLabSyncTests
{
    [Fact]
    public async Task Issues_are_mapped_from_labels_and_read_across_pages()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer { PageSize = 1 };
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1", "SYS.2"], "Power window"));
        server.Issues.Add(Issue(2, ["sw-req", "poly:SWE-7"], "Lift control"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Equal(GitLabSyncOutcome.Succeeded, result.Outcome);
        Assert.Equal(2, result.Stats.Issues);
        Assert.Equal(2, result.Stats.Added);
        Assert.Equal(2, result.Import.Scan.Declarations.Count);
        var sys = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SYS-1");
        Assert.Equal(TraceNodeKind.SystemRequirement, sys.Kind);
        Assert.Equal("Power window", sys.Title);
        Assert.Equal(new[] { "SYS.2" }, sys.Processes);
        Assert.Equal(TraceNodeKind.SoftwareRequirement,
            Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SWE-7").Kind);
        Assert.Equal(2, server.Requests.Count(path => path.Contains("/issues?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Second_sync_asks_for_updates_only_and_reuses_unchanged_issues()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        await service.SyncAsync(CreateConfig());
        Assert.DoesNotContain(server.Requests, path => path.Contains("updated_after", StringComparison.Ordinal));

        server.Requests.Clear();
        var second = await service.SyncAsync(CreateConfig());

        Assert.Contains(server.Requests, path => path.Contains("updated_after=", StringComparison.Ordinal));
        Assert.Equal(1, second.Stats.Unchanged);
        Assert.Equal(0, second.Import.Mapped);
        Assert.Equal("SYS-1", Assert.Single(second.Import.Scan.Declarations).Id);
        Assert.True(File.Exists(GitLabSyncState.GetPath(temp.Root)));
    }

    [Fact]
    public async Task Deleting_the_snapshot_falls_back_to_a_full_mapping()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);
        await service.SyncAsync(CreateConfig());

        File.Delete(GitLabSyncState.GetPath(temp.Root));
        server.Requests.Clear();
        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(1, second.Stats.Added);
        Assert.Equal(0, second.Stats.Unchanged);
        Assert.DoesNotContain(server.Requests, path => path.Contains("updated_after", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rate_limited_requests_are_retried_before_failing()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer { RateLimitHits = 1 };
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Equal(GitLabSyncOutcome.Succeeded, result.Outcome);
        Assert.Equal("SYS-1", Assert.Single(result.Import.Scan.Declarations).Id);
    }

    [Fact]
    public async Task A_corrupt_snapshot_is_ignored_and_reported()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        var path = GitLabSyncState.GetPath(temp.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ not json");
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Equal("SYS-1", Assert.Single(result.Import.Scan.Declarations).Id);
        Assert.Contains(result.Problems, problem => problem.Contains("snapshot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sync_is_recorded_in_the_audit_chain()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        await service.SyncAsync(CreateConfig());

        var entries = await new TraceAuditLog(temp.Root).ReadAsync();
        Assert.Contains(entries, entry => entry.Action == TraceAuditActions.GitLabSync);
        Assert.True((await new TraceAuditLog(temp.Root).VerifyAsync()).IsValid);
    }

    [Fact]
    public async Task Missing_token_is_reported_before_any_request()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore(), temp.Root);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SyncAsync(CreateConfig()));

        Assert.Contains("GitLab token", exception.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_mapped_issue_without_an_identity_label_is_a_missing_id()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req"], "No identity"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Empty(result.Import.Scan.Declarations);
        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingId);
    }

    [Fact]
    public async Task Issues_without_a_mapped_kind_are_ignored_silently()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["documentation", "poly:DOC-1"], "Docs"));
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Empty(result.Import.Scan.Declarations);
        Assert.Empty(result.Import.Scan.Diagnostics);
    }

    [Fact]
    public async Task An_incomplete_config_is_rejected_before_any_request()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SyncAsync(new GitLabProjectConfig { Project = string.Empty }));

        Assert.Contains("project", exception.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_failed_link_request_is_reported_without_aborting_the_sync()
    {
        using var temp = new TempDirectory();
        var server = new FakeGitLabServer();
        server.Issues.Add(Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        server.FailingLinkIssues.Add(1);
        using var http = new HttpClient(server);
        using var client = new GitLabApiClient(http, ApiRoot);
        var service = new GitLabSyncService(client, new InMemoryGitLabTokenStore("token"), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Equal(GitLabSyncOutcome.Partial, result.Outcome);
        Assert.Contains(result.Problems, problem => problem.Contains("links could not be read", StringComparison.Ordinal));
        Assert.Single(result.Import.Scan.Declarations);
    }

    internal static GitLabProjectConfig CreateConfig(bool includeCommits = false) => new()
    {
        BaseUrl = "https://gitlab.test",
        Project = "group/proj",
        IdLabelPrefix = "poly:",
        Kinds =
        [
            new GitLabLabelKind { Label = "sys-req", Kind = TraceNodeKind.SystemRequirement },
            new GitLabLabelKind { Label = "sw-req", Kind = TraceNodeKind.SoftwareRequirement },
            new GitLabLabelKind { Label = "unit-test", Kind = TraceNodeKind.UnitTest },
            new GitLabLabelKind { Label = "sys-test", Kind = TraceNodeKind.SystemQualificationTest },
            new GitLabLabelKind { Label = "bug", Kind = TraceNodeKind.Problem }
        ],
        IncludeCommits = includeCommits
    };

    internal static object Issue(
        long iid,
        string[] labels,
        string title,
        string updatedAt = "2026-12-01T10:00:00Z",
        string? description = null) => new
    {
        iid,
        title,
        description,
        state = "opened",
        labels,
        updated_at = updatedAt,
        web_url = $"https://gitlab.test/group/proj/-/issues/{iid}"
    };

    internal static object Link(long iid, string linkType, string title = "linked") => new
    {
        iid,
        title,
        state = "opened",
        link_type = linkType
    };

    internal static object MergeRequest(
        long iid,
        string title,
        string description,
        string state = "merged",
        string sha = "0123456789abcdef0123456789abcdef01234567",
        string pipeline = "success") => new
    {
        iid,
        title,
        description,
        state,
        sha,
        merged_at = state == "merged" ? "2026-12-02T09:30:00Z" : null,
        source_branch = "feature/x",
        web_url = $"https://gitlab.test/group/proj/-/merge_requests/{iid}",
        author = new { username = "alice" },
        head_pipeline = new { status = pipeline }
    };

    internal static object Commit(string sha, string title) => new
    {
        id = sha,
        short_id = sha[..8],
        title,
        author_name = "Bob",
        committed_date = "2026-12-02T08:00:00Z",
        web_url = $"https://gitlab.test/group/proj/-/commit/{sha}"
    };

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };

    internal static readonly Uri ApiRoot = new("https://gitlab.test/api/v4/");

    internal sealed class FakeGitLabServer : HttpMessageHandler
    {
        public List<object> Issues { get; } = [];
        public Dictionary<long, List<object>> Links { get; } = [];
        public List<object> MergeRequests { get; } = [];
        public Dictionary<long, List<object>> Commits { get; } = [];
        public List<string> Requests { get; } = [];
        public HashSet<long> FailingLinkIssues { get; } = [];
        public int PageSize { get; set; } = 100;
        public int RateLimitHits { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var pathAndQuery = request.RequestUri!.PathAndQuery;
            Requests.Add(pathAndQuery);
            if (RateLimitHits > 0)
            {
                RateLimitHits--;
                var limited = new HttpResponseMessage((HttpStatusCode)429);
                limited.Headers.Add("Retry-After", "0");
                return Task.FromResult(limited);
            }

            var path = request.RequestUri.AbsolutePath;
            var page = ReadInt(request.RequestUri.Query, "page") ?? 1;

            if (path.EndsWith("/links", StringComparison.Ordinal))
            {
                var iid = ReadTrailingIid(path, "/links");
                if (FailingLinkIssues.Contains(iid))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                }

                return Task.FromResult(Json(Links.TryGetValue(iid, out var links) ? links : []));
            }

            if (path.EndsWith("/commits", StringComparison.Ordinal))
            {
                var iid = ReadTrailingIid(path, "/commits");
                return Task.FromResult(Json(Commits.TryGetValue(iid, out var commits) ? commits : []));
            }

            if (path.EndsWith("/merge_requests", StringComparison.Ordinal))
            {
                return Task.FromResult(Page(MergeRequests, page));
            }

            return Task.FromResult(Page(Issues, page));
        }

        private HttpResponseMessage Page(IReadOnlyList<object> items, int page)
        {
            var slice = items.Skip((page - 1) * PageSize).Take(PageSize).ToList();
            var response = Json(slice);
            if (page * PageSize < items.Count)
            {
                response.Headers.Add("X-Next-Page", (page + 1).ToString());
            }

            return response;
        }

        private static long ReadTrailingIid(string path, string suffix)
        {
            var trimmed = path[..^suffix.Length];
            var start = trimmed.LastIndexOf('/');
            return long.TryParse(trimmed[(start + 1)..], out var iid) ? iid : 0;
        }

        private static int? ReadInt(string query, string name)
        {
            foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2 && parts[0] == name && int.TryParse(parts[1], out var value))
                {
                    return value;
                }
            }

            return null;
        }
    }
}
