using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitLabReconciliationTests
{
    [Fact]
    public async Task Reconciliation_reports_remote_only_local_only_and_drifted_items()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));
        await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        fixture.Server.Issues.Clear();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(
            1,
            ["sys-req", "poly:SYS-1"],
            "Power window with anti-pinch",
            updatedAt: "2026-12-03T10:00:00Z"));
        var local = LocalGraph("SWE-9");

        var second = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig(), local);

        Assert.NotNull(second.Reconciliation);
        var reconciliation = second.Reconciliation!.Reconciliation;
        Assert.Equal("SYS-1", Assert.Single(reconciliation.MissingLocally).ItemId);
        Assert.Equal("SWE-9", Assert.Single(reconciliation.MissingRemotely).ItemId);
        Assert.Equal("SYS-1", Assert.Single(reconciliation.Drifted).ItemId);
        Assert.True(File.Exists(GitLabReconciliationStore.GetPath(fixture.Root)));
        Assert.Contains(
            await new TraceAuditLog(fixture.Root).ReadAsync(),
            entry => entry.Action == TraceAuditActions.GitLabReconcile);
    }

    [Fact]
    public async Task Reconciliation_is_not_recorded_without_a_local_graph()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "Power window"));

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        Assert.Null(result.Reconciliation);
        Assert.False(File.Exists(GitLabReconciliationStore.GetPath(fixture.Root)));
    }

    private static TraceGraph LocalGraph(params string[] ids) => TraceGraphBuilder.Build(new TraceScanResult
    {
        RootPath = "/local",
        Revision = "local-rev",
        Declarations =
        [
            .. ids.Select(id => new TraceDeclaration
            {
                Id = id,
                Kind = TraceNodeKind.SoftwareRequirement,
                Title = id,
                Source = new TraceSourceLocation(Path.Combine("/local", "requirements.md"), 1),
                Revision = "local-revision"
            })
        ]
    });

    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly HttpClient _http;

        public Fixture()
        {
            Server = new GitLabSyncTests.FakeGitLabServer();
            _http = new HttpClient(Server);
            Service = new GitLabSyncService(
                new GitLabApiClient(_http, GitLabSyncTests.ApiRoot),
                new InMemoryGitLabTokenStore("token"),
                _temp.Root);
        }

        public string Root => _temp.Root;

        public GitLabSyncTests.FakeGitLabServer Server { get; }

        public GitLabSyncService Service { get; }

        public void Dispose()
        {
            _http.Dispose();
            _temp.Dispose();
        }
    }
}

public sealed class GitLabEvidenceTests
{
    [Fact]
    public async Task A_sealed_package_records_merged_merge_requests()
    {
        using var temp = new TempDirectory();
        var evidence = new SupGitLabEvidence(
            "rev-1",
            DateTimeOffset.UtcNow,
            "group/proj",
            3,
            [
                new SupGitLabMergeRequestRecord(
                    12,
                    "Add lift",
                    "0123456789abcdef",
                    DateTimeOffset.Parse("2026-12-02T09:30:00Z"),
                    "success",
                    "feature/lift",
                    "https://gitlab.test/group/proj/-/merge_requests/12")
            ]);

        var package = await new TraceEvidenceStore(temp.Root).CreateAsync(
            TraceGraph.Empty,
            "rev-1",
            baseline: null,
            DateTimeOffset.UtcNow,
            [],
            [],
            evidence);

        Assert.Contains(package.Manifest.Files, file => file.Name == "gitlab.json");
        Assert.True((await TraceEvidenceStore.VerifyAsync(package.DirectoryPath)).IsValid);
        var json = await File.ReadAllTextAsync(Path.Combine(package.DirectoryPath, "gitlab.json"));
        using var document = JsonDocument.Parse(json);
        var mergeRequest = Assert.Single(document.RootElement.GetProperty("mergeRequests").EnumerateArray());
        Assert.Equal(12, mergeRequest.GetProperty("iid").GetInt64());
        Assert.Equal("success", mergeRequest.GetProperty("pipeline").GetString());
        Assert.Equal(3, document.RootElement.GetProperty("issueCount").GetInt32());
    }

    [Fact]
    public async Task A_package_without_gitlab_evidence_has_no_gitlab_file()
    {
        using var temp = new TempDirectory();

        var package = await new TraceEvidenceStore(temp.Root).CreateAsync(
            TraceGraph.Empty,
            "rev-1",
            baseline: null,
            DateTimeOffset.UtcNow,
            []);

        Assert.DoesNotContain(package.Manifest.Files, file => file.Name == "gitlab.json");
        Assert.False(File.Exists(Path.Combine(package.DirectoryPath, "gitlab.json")));
    }

    [Fact]
    public async Task The_config_round_trips_through_json()
    {
        using var temp = new TempDirectory();
        var path = GitLabProjectConfigStore.GetConfigPath(temp.Root);
        var config = GitLabSyncTests.CreateConfig(includeCommits: true) with
        {
            AttributeLabels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [TraceAttributeNames.Status] = "status:"
            },
            Links = [new GitLabLinkRule { Type = "blocks", Relation = TraceRelationKind.Refines }]
        };

        await GitLabProjectConfigStore.SaveAsync(path, config);
        var loaded = await GitLabProjectConfigStore.LoadAsync(path);

        Assert.Equal("group/proj", loaded.Project);
        Assert.Equal(TraceNodeKind.SystemRequirement, loaded.Kinds[0].Kind);
        Assert.True(loaded.IncludeCommits);
        Assert.Equal("status:", loaded.AttributeLabels[TraceAttributeNames.Status]);
        Assert.Equal(TraceRelationKind.Refines, Assert.Single(loaded.Links).Relation);
    }
}
