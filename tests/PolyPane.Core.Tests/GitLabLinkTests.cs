using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitLabLinkTests
{
    [Fact]
    public async Task A_declared_link_rule_becomes_a_relation()
    {
        using var fixture = new Fixture();
        var server = fixture.Server;
        server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "Parent"));
        server.Issues.Add(GitLabSyncTests.Issue(2, ["sys-req", "poly:SYS-2"], "Child"));
        server.Links[2] = [GitLabSyncTests.Link(1, "blocks")];
        var config = GitLabSyncTests.CreateConfig() with
        {
            Links = [new GitLabLinkRule { Type = "blocks", Relation = TraceRelationKind.Refines }]
        };

        var result = await fixture.Service.SyncAsync(config);

        var child = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SYS-2");
        var link = Assert.Single(child.Links);
        Assert.Equal(TraceRelationKind.Refines, link.Kind);
        Assert.Equal("SYS-1", link.Target);
        Assert.Empty(result.Import.Scan.Diagnostics);
    }

    [Fact]
    public async Task A_blocking_link_reverses_the_reciprocal_link_type()
    {
        using var fixture = new Fixture();
        var server = fixture.Server;
        server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "Parent"));
        server.Issues.Add(GitLabSyncTests.Issue(2, ["sys-req", "poly:SYS-2"], "Child"));
        server.Links[1] = [GitLabSyncTests.Link(2, "is_blocked_by")];
        var config = GitLabSyncTests.CreateConfig() with
        {
            Links = [new GitLabLinkRule { Type = "blocks", Relation = TraceRelationKind.Refines }]
        };

        var result = await fixture.Service.SyncAsync(config);

        var child = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SYS-2");
        Assert.Contains(child.Links, link => link.Kind == TraceRelationKind.Refines && link.Target == "SYS-1");
    }

    [Fact]
    public async Task A_test_issue_link_infers_verified_by()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(2, ["unit-test", "poly:UT-1"], "Lift unit test"));
        fixture.Server.Links[1] = [GitLabSyncTests.Link(2, "relates_to")];

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var requirement = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SWE-1");
        Assert.Contains(requirement.Links, link => link.Kind == TraceRelationKind.VerifiedBy && link.Target == "UT-1");
    }

    [Fact]
    public async Task A_test_issue_reporting_the_link_still_yields_verified_by()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sw-req", "poly:SWE-1"], "Lift control"));
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(2, ["unit-test", "poly:UT-1"], "Lift unit test"));
        fixture.Server.Links[2] = [GitLabSyncTests.Link(1, "relates_to")];

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        var requirement = Assert.Single(result.Import.Scan.Declarations, item => item.Id == "SWE-1");
        Assert.Contains(requirement.Links, link => link.Kind == TraceRelationKind.VerifiedBy && link.Target == "UT-1");
    }

    [Fact]
    public async Task A_link_without_a_declared_or_inferable_relation_is_reported_not_dropped()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "First"));
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(2, ["sys-req", "poly:SYS-2"], "Second"));
        fixture.Server.Links[1] = [GitLabSyncTests.Link(2, "relates_to")];

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        Assert.DoesNotContain(result.Import.Scan.Declarations, item => item.Links.Count > 0);
        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.UnknownRelationKind);
    }

    [Fact]
    public async Task A_link_to_an_issue_outside_the_graph_is_a_dangling_target()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1"], "First"));
        fixture.Server.Links[1] = [GitLabSyncTests.Link(99, "relates_to")];

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.DanglingTarget && diagnostic.NodeId == "SYS-1");
    }

    [Fact]
    public async Task An_unknown_process_label_is_reported()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(1, ["sys-req", "poly:SYS-1", "SYS.9"], "First"));

        var result = await fixture.Service.SyncAsync(GitLabSyncTests.CreateConfig());

        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.UnknownProcess);
    }

    [Fact]
    public async Task Attribute_labels_map_to_validated_attributes()
    {
        using var fixture = new Fixture();
        fixture.Server.Issues.Add(GitLabSyncTests.Issue(
            1,
            ["sw-req", "poly:SWE-1", "status:pending", "owner:alice"],
            "Lift control"));
        var config = GitLabSyncTests.CreateConfig() with
        {
            AttributeLabels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [TraceAttributeNames.Status] = "status:",
                [TraceAttributeNames.Owner] = "owner:"
            }
        };

        var result = await fixture.Service.SyncAsync(config);

        var requirement = Assert.Single(result.Import.Scan.Declarations);
        Assert.Equal("pending", requirement.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("alice", requirement.GetAttribute(TraceAttributeNames.Owner));
        Assert.Contains(result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue);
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
