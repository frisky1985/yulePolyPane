using System.Net;
using PolyPane.Core.Team;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class OrganizationTemplateTests
{
    [Fact]
    public void Built_in_templates_have_unique_ids_and_the_expected_documents()
    {
        Assert.Equal(
            OrganizationTemplateCatalog.All.Count,
            OrganizationTemplateCatalog.All.Select(template => template.Id).Distinct().Count());

        var baseline = OrganizationTemplateCatalog.Find("aspice-baseline");
        Assert.NotNull(baseline);
        Assert.Equal(7, baseline!.Documents.Count);
        Assert.False(baseline.ToRuleConfiguration().HasOverrides);
        Assert.Null(OrganizationTemplateCatalog.Find("missing"));
    }

    [Fact]
    public void Rule_presets_apply_severity_and_disabled_rules()
    {
        var strict = OrganizationTemplateCatalog.Find("aspice-strict")!.ToRuleConfiguration();
        Assert.Equal(
            TraceDiagnosticSeverity.Error,
            strict.EffectiveSeverity(TraceDiagnosticCode.MissingTestResult));
        Assert.Equal(
            TraceDiagnosticSeverity.Warning,
            strict.EffectiveSeverity(TraceDiagnosticCode.UnexpectedProcessAssignment));
        Assert.Equal(3, strict.Settings.Count);

        var light = OrganizationTemplateCatalog.Find("lightweight-review")!.ToRuleConfiguration();
        Assert.False(light.IsEnabled(TraceDiagnosticCode.MissingTestResult));
        Assert.Equal(TraceDiagnosticSeverity.Info, light.EffectiveSeverity(TraceDiagnosticCode.MissingImpact));
        Assert.Equal(3, light.Settings.Count);
    }

    [Fact]
    public void Unknown_rule_codes_are_rejected()
    {
        var template = new OrganizationTemplate
        {
            Id = "custom",
            Name = "Custom",
            Rules = [new TemplateRulePreset { Code = "NotARule" }]
        };

        var exception = Assert.Throws<InvalidDataException>(() => template.ToRuleConfiguration());
        Assert.Contains("NotARule", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Document_check_matches_file_names_case_insensitively()
    {
        var template = OrganizationTemplateCatalog.Find("lightweight-review")!;

        var statuses = OrganizationTemplateCatalog.CheckDocuments(
            template,
            ["/project/01-stakeholder-and-system.md", "/project/04-verification.md"]);

        Assert.Equal(3, statuses.Count);
        Assert.True(statuses.Single(status => status.Document.FileName == "01-stakeholder-and-system.md").Present);
        Assert.True(statuses.Single(status => status.Document.FileName == "04-verification.md").Present);
        Assert.False(statuses.Single(status => status.Document.FileName == "03-software-requirement.md").Present);
    }
}

public sealed class TeamAuditSummaryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Summary_counts_by_action_and_project_inside_the_window()
    {
        var records = new[]
        {
            Record("demo", "trace.link", Start),
            Record("demo", "trace.link", Start.AddHours(1)),
            Record("demo", "team.push", Start.AddHours(2)),
            Record("other", "trace.link", Start.AddHours(3)),
            Record("other", "trace.link", Start.AddDays(-2))
        };

        var summary = TeamAuditSummary.Build(records, Start);

        Assert.Equal(4, summary.Total);
        Assert.Equal(2, summary.ProjectCount);
        Assert.Equal(Start.AddHours(3), summary.LatestAt);
        Assert.Equal(["trace.link", "team.push"], summary.ByAction.Select(bucket => bucket.Key));
        Assert.Equal(3, summary.ByAction[0].Count);
        Assert.Equal(["demo", "other"], summary.ByProject.Select(bucket => bucket.Key));
    }

    [Fact]
    public void An_empty_summary_has_no_latest_time()
    {
        var summary = TeamAuditSummary.Build([]);

        Assert.Equal(0, summary.Total);
        Assert.Equal(0, summary.ProjectCount);
        Assert.Null(summary.LatestAt);
        Assert.Empty(summary.ByAction);
    }

    internal static TeamAuditRecord Record(string projectId, string action, DateTimeOffset at) => new()
    {
        ProjectId = projectId,
        Action = action,
        At = at,
        Actor = "ada",
        Target = "SWER-001"
    };
}

public sealed class TeamAuditReportTests
{
    [Fact]
    public void Markdown_and_html_render_counts_and_escape_values()
    {
        var records = new[]
        {
            new TeamAuditRecord
            {
                ProjectId = "demo",
                Action = "trace.link",
                At = new DateTimeOffset(2026, 12, 25, 3, 4, 0, TimeSpan.Zero),
                Actor = "ada",
                Target = "SWER|001",
                Detail = "<script>"
            }
        };
        var summary = TeamAuditSummary.Build(records);

        var markdown = TeamAuditReport.ToMarkdown("demo", summary, records);
        var html = TeamAuditReport.ToHtml("demo", summary, records);

        Assert.Contains("demo", markdown, StringComparison.Ordinal);
        Assert.Contains("| trace.link | 1 |", markdown, StringComparison.Ordinal);
        Assert.Contains("SWER\\|001", markdown, StringComparison.Ordinal);
        Assert.Contains("<td>trace.link</td>", html, StringComparison.Ordinal);
        Assert.Contains("SWER|001", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
    }
}

public sealed class InMemoryAuditStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Append_is_idempotent_and_queries_filter_and_order()
    {
        var store = new InMemoryAuditStore();
        var first = TeamAuditSummaryTests.Record("demo", "trace.link", Start);
        var second = TeamAuditSummaryTests.Record("demo", "team.push", Start.AddHours(1));

        Assert.Equal(2, await store.AppendAsync("demo", [first, second]));
        Assert.Equal(0, await store.AppendAsync("demo", [first, second]));

        var older = TeamAuditSummaryTests.Record("other", "trace.link", Start.AddDays(-1));
        await store.AppendAsync("other", [older]);

        var all = await store.QueryAsync();
        var demoOnly = await store.QueryAsync("demo");
        var links = await store.QueryAsync(action: "trace.link", since: Start);

        Assert.Equal(3, all.Count);
        Assert.Equal(Start.AddHours(1), all[0].At);
        Assert.Equal(2, demoOnly.Count);
        Assert.Single(links);
        Assert.Equal("demo", links[0].ProjectId);
    }

    [Fact]
    public async Task Query_rejects_a_non_positive_limit()
    {
        var store = new InMemoryAuditStore();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(max: 0));
    }
}

public sealed class TeamAuditClientTests
{
    [Fact]
    public async Task Push_uploads_the_entries_and_reads_the_accepted_count()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"projectId":"demo","accepted":2}""");
        using var client = new TeamServerClient(
            new HttpClient(handler),
            new Uri("http://team.local:5290/"),
            "secret-token",
            TeamRole.Reviewer);

        var result = await client.PushAuditAsync(
            "demo",
            [
                TeamAuditSummaryTests.Record("demo", "trace.link", DateTimeOffset.UnixEpoch),
                TeamAuditSummaryTests.Record("demo", "team.push", DateTimeOffset.UnixEpoch.AddMinutes(1))
            ]);

        Assert.True(result.Success);
        Assert.Contains("2 new audit line", result.Message, StringComparison.Ordinal);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://team.local:5290/api/projects/demo/audit", request.Uri);
        Assert.Equal("reviewer", request.Role);
        Assert.Contains("\"action\": \"trace.link\"", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Query_reads_the_summary_envelope()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """
            {"summary":{"total":1,"projectCount":1,"since":"2026-12-01T00:00:00+00:00",
              "latestAt":"2026-12-25T03:04:00+00:00",
              "byAction":[{"key":"trace.link","count":1,"lastAt":"2026-12-25T03:04:00+00:00"}],
              "byProject":[{"key":"demo","count":1,"lastAt":"2026-12-25T03:04:00+00:00"}]},
             "records":[{"projectId":"demo","action":"trace.link","at":"2026-12-25T03:04:00+00:00","actor":"ada","target":"SWER-001","detail":""}]}
            """);
        using var client = new TeamServerClient(new HttpClient(handler), new Uri("http://team.local:5290/"));

        var result = await client.QueryAuditAsync(
            "demo",
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(1, result.Summary.Total);
        Assert.Equal("trace.link", Assert.Single(result.Records).Action);
        var uri = Assert.Single(handler.Requests).Uri;
        Assert.StartsWith("http://team.local:5290/api/audit?projectId=demo&since=", uri, StringComparison.Ordinal);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public RecordingHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public List<(HttpMethod Method, string Uri, string Authorization, string Role, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var role = request.Headers.TryGetValues(TeamRoles.HeaderName, out var values)
                ? string.Join(",", values)
                : string.Empty;
            Requests.Add((
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString() ?? string.Empty,
                role,
                body));
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
