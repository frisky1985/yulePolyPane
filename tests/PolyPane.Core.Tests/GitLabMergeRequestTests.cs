using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitLabMergeRequestTests
{
    [Fact]
    public async Task Only_merged_merge_requests_become_code_units()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "Closes #1"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(6, "Work in progress", "WIP", state: "opened"));

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var unit = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "GL-MR-5");
        Assert.Equal(TraceNodeKind.CodeUnit, unit.Kind);
        Assert.Equal("Add lift", unit.Title);
        Assert.Contains("merge_requests/5", unit.Source.FilePath, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Import.Scan.Declarations, item => item.Id == "GL-MR-6");
        Assert.Equal("success", unit.GetAttribute("gitlab_pipeline"));
        Assert.Equal("alice", unit.GetAttribute(TraceAttributeNames.Owner));
    }

    [Fact]
    public async Task A_closing_keyword_links_the_issue_to_the_code_unit()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "This closes #1."));

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var requirement = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SWE-1");
        Assert.Contains(requirement.Links,
            link => link.Kind == TraceRelationKind.Implements && link.Target == "GL-MR-5");
    }

    [Fact]
    public async Task Commits_are_expanded_into_their_own_code_units_when_requested()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "Fixes #1"));
        fixture.Server.Commits[5] = [GitLabSyncTests.Commit("abcdef1234567890abcdef1234567890abcdef12", "Add lift")];

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig(includeCommits: true));

        var commit = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "GL-C-abcdef12");
        Assert.Equal(TraceNodeKind.CodeUnit, commit.Kind);
        var requirement = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SWE-1");
        Assert.Contains(requirement.Links,
            link => link.Kind == TraceRelationKind.Implements && link.Target == "GL-MR-5");
        Assert.Contains(requirement.Links,
            link => link.Kind == TraceRelationKind.Implements && link.Target == "GL-C-abcdef12");
    }

    [Fact]
    public async Task A_merge_request_reference_outside_the_graph_is_reported()
    {
        using var fixture = new Fixture();
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "Closes #99"));

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.DanglingTarget &&
                          diagnostic.Message.Contains("!5", StringComparison.Ordinal));
        Assert.Single(result.Import.Scan.Declarations, item => item.Id == "GL-MR-5");
    }

    [Fact]
    public async Task Merge_requests_are_skipped_when_the_config_disables_them()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "Closes #1"));

        var result = await fixture.Service.SyncAsync(
            GitLabSyncTests.CreateConfig() with { IncludeMergeRequests = false });

        Assert.DoesNotContain(result.Import.Scan.Declarations, item => item.Id == "GL-MR-5");
        Assert.Equal(0, result.Stats.MergeRequests);
    }

    [Fact]
    public async Task A_second_sync_keeps_the_implements_edge_that_was_added_from_the_merge_request()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.MergeRequests.Add(GitLabSyncTests.MergeRequest(5, "Add lift", "Closes #1"));
        await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var second = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var requirement = Assert.Single(second.Import.Scan.Declarations, item => item.Id == "SWE-1");
        var implements = Assert.Single(requirement.Links, link => link.Kind == TraceRelationKind.Implements);
        Assert.Equal("GL-MR-5", implements.Target);
        Assert.Equal(1, second.Stats.Unchanged);
    }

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

        public GitLabSyncTests.FakeGitLabServer Server { get; }

        public GitLabSyncService Service { get; }

        public void Dispose()
        {
            _http.Dispose();
            _temp.Dispose();
        }
    }
}
