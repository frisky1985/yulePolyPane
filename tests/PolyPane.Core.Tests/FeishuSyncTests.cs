using System.Net;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FeishuSyncTests
{
    [Fact]
    public async Task Second_sync_reuses_unchanged_records_instead_of_mapping_them_again()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var first = await service.SyncAsync(CreateConfig());

        Assert.Equal(FeishuSyncOutcome.Succeeded, first.Outcome);
        Assert.Equal(1, first.Stats.Records);
        Assert.Equal(1, first.Stats.Added);
        Assert.Equal(0, first.Stats.Unchanged);
        Assert.Single(first.Import.Scan.Declarations);
        var snapshotPath = FeishuSyncState.GetPath(temp.Root);
        Assert.True(File.Exists(snapshotPath));

        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(FeishuSyncOutcome.Succeeded, second.Outcome);
        Assert.Equal(1, second.Stats.Records);
        Assert.Equal(0, second.Stats.Added);
        Assert.Equal(0, second.Stats.Updated);
        Assert.Equal(1, second.Stats.Unchanged);
        var declaration = Assert.Single(second.Import.Scan.Declarations);
        Assert.Equal("SYS-1", declaration.Id);
        Assert.Equal("Power window", declaration.Title);

        var snapshot = await FeishuSyncState.LoadAsync(snapshotPath);
        var entry = Assert.Single(snapshot.Records);
        Assert.Equal("rec1", entry.RecordId);
        Assert.False(string.IsNullOrWhiteSpace(entry.FieldsSha256));
        Assert.NotNull(entry.Declaration);
        Assert.Equal("Power window", entry.Declaration!.Title);
        Assert.Null(entry.MissingSince);
    }

    [Fact]
    public async Task Deleting_the_snapshot_falls_back_to_a_full_mapping()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var snapshotPath = FeishuSyncState.GetPath(temp.Root);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        await service.SyncAsync(CreateConfig());

        File.Delete(snapshotPath);
        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(1, second.Stats.Added);
        Assert.Equal(0, second.Stats.Unchanged);
        Assert.Equal("SYS-1", Assert.Single(second.Import.Scan.Declarations).Id);
    }

    [Fact]
    public async Task Changed_content_is_mapped_again_and_reported_as_updated()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        await service.SyncAsync(CreateConfig());

        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window with anti-pinch"))];
        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(1, second.Stats.Updated);
        Assert.Equal(0, second.Stats.Unchanged);
        Assert.Equal("Power window with anti-pinch", Assert.Single(second.Import.Scan.Declarations).Title);
    }

    [Fact]
    public async Task A_binding_change_invalidates_the_snapshot()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] =
        [
            Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"), ("Summary", "Lift control"))
        ];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        await service.SyncAsync(CreateConfig());

        var config = CreateConfig();
        var rebound = config with
        {
            Tables = [config.Tables[0] with { TitleField = "Summary" }]
        };
        var second = await service.SyncAsync(rebound);

        Assert.Equal(1, second.Stats.Updated);
        Assert.Equal("Lift control", Assert.Single(second.Import.Scan.Declarations).Title);
    }

    [Fact]
    public async Task A_failed_table_replays_cached_declarations_and_reports_partial()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        server.Records["tbl_bug"] = [Record("rec-bug", ("Defect ID", "BUG-1"), ("Summary", "Window jams"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        var config = CreateConfig(withProblemTable: true);
        var first = await service.SyncAsync(config);
        var before = TraceGraphBuilder.Build(first.Import.Scan);

        server.Failing.Add("tbl_req");
        var second = await service.SyncAsync(config);
        var after = TraceGraphBuilder.Build(second.Import.Scan);

        Assert.Equal(FeishuSyncOutcome.Partial, second.Outcome);
        Assert.Equal(1, second.Stats.FailedTables);
        Assert.Equal(1, second.Stats.Records);
        Assert.NotEmpty(second.Problems);
        Assert.Contains(second.Problems, problem => problem.Contains("tbl_req", StringComparison.Ordinal));
        Assert.Equal(
            before.Nodes.Select(node => node.Id).OrderBy(id => id, StringComparer.Ordinal),
            after.Nodes.Select(node => node.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(0, second.Stats.Added);
        Assert.Equal(1, second.Stats.Unchanged);

        var snapshot = await FeishuSyncState.LoadAsync(FeishuSyncState.GetPath(temp.Root));
        Assert.Equal(2, snapshot.Records.Count);
        Assert.All(snapshot.Records, record => Assert.Null(record.MissingSince));
    }

    [Fact]
    public async Task A_record_removed_remotely_leaves_the_graph_and_is_marked_missing()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] =
        [
            Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window")),
            Record("rec2", ("Req ID", "SYS-2"), ("Title", "Door lock"))
        ];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var snapshotPath = FeishuSyncState.GetPath(temp.Root);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        await service.SyncAsync(CreateConfig());

        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(FeishuSyncOutcome.Succeeded, second.Outcome);
        Assert.Equal("SYS-1", Assert.Single(second.Import.Scan.Declarations).Id);
        var snapshot = await FeishuSyncState.LoadAsync(snapshotPath);
        Assert.Equal(2, snapshot.Records.Count);
        var removed = Assert.Single(snapshot.Records, record => record.RecordId == "rec2");
        Assert.NotNull(removed.MissingSince);
        Assert.Null(Assert.Single(snapshot.Records, record => record.RecordId == "rec1").MissingSince);
    }

    [Fact]
    public async Task Records_without_a_business_code_are_reported_every_sync()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Title", "No code here"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var first = await service.SyncAsync(CreateConfig());
        var second = await service.SyncAsync(CreateConfig());

        Assert.Equal(FeishuSyncOutcome.Partial, first.Outcome);
        Assert.Equal(FeishuSyncOutcome.Partial, second.Outcome);
        Assert.Empty(second.Import.Scan.Declarations);
        Assert.Contains(second.Import.Scan.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingId);
        Assert.Equal(0, second.Stats.Added);
    }

    [Fact]
    public async Task A_corrupted_snapshot_is_ignored_instead_of_failing_the_sync()
    {
        using var temp = new TempDirectory();
        var snapshotPath = FeishuSyncState.GetPath(temp.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
        await File.WriteAllTextAsync(snapshotPath, "{ not json");

        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Equal(FeishuSyncOutcome.Partial, result.Outcome);
        Assert.Equal(1, result.Stats.Added);
        Assert.Single(result.Import.Scan.Declarations);
        Assert.Contains(result.Problems, problem => problem.Contains("snapshot", StringComparison.OrdinalIgnoreCase));
        var rewritten = await FeishuSyncState.LoadAsync(snapshotPath);
        Assert.Null(rewritten.LoadProblem);
        Assert.Single(rewritten.Records);
    }

    [Fact]
    public async Task Declared_attribute_fields_feed_the_item_and_the_coverage_count()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] =
        [
            Record(
                "rec-req",
                ("Req ID", "SYS-1"),
                ("Title", "Power window"),
                ("Owner", "Zhang San"),
                ("Status", "shipped"),
                ("Verification", "test"),
                ("Verified by", new[] { new { record_ids = new[] { "rec-test" }, table_id = "tbl_test" } }))
        ];
        server.Records["tbl_test"] =
        [
            Record("rec-test", ("Test ID", "TST-1"), ("Name", "Anti-pinch test"), ("Test result", "pass"))
        ];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var result = await service.SyncAsync(CreateAttributeConfig());
        var graph = TraceGraphBuilder.Build(result.Import.Scan);

        var requirement = graph.Nodes.Single(node => node.Id == "SYS-1");
        Assert.Equal("Zhang San", requirement.GetAttribute(TraceAttributeNames.Owner));
        Assert.Equal("shipped", requirement.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("test", requirement.GetAttribute(TraceAttributeNames.Verification));
        Assert.Null(requirement.GetAttribute(TraceAttributeNames.Result));

        var test = graph.Nodes.Single(node => node.Id == "TST-1");
        Assert.Equal(TraceTestOutcome.Pass, TraceTestCoverage.OutcomeOf(test));
        var coverage = TraceTestCoverage.Build(graph);
        Assert.Equal(1, coverage.Covered);
        Assert.Equal(TraceCoverageState.Covered, Assert.Single(coverage.Entries).State);

        var invalid = Assert.Single(
            result.Import.Scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue);
        Assert.Contains("shipped", invalid.Message, StringComparison.Ordinal);
        Assert.Equal(FeishuSyncOutcome.Succeeded, result.Outcome);
    }

    [Fact]
    public async Task Attribute_mapping_is_part_of_the_snapshot_fingerprint()
    {
        using var temp = new TempDirectory();
        var server = new FakeServer();
        server.Records["tbl_req"] = [Record("rec1", ("Req ID", "SYS-1"), ("Title", "Power window"), ("Owner", "Zhang San"))];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        var config = CreateConfig();
        await service.SyncAsync(config);
        var configured = AddOwnerMapping(config);

        var second = await service.SyncAsync(configured);

        Assert.Equal(1, second.Stats.Updated);
        var declaration = Assert.Single(second.Import.Scan.Declarations);
        Assert.Equal("Zhang San", declaration.GetAttribute(TraceAttributeNames.Owner));
    }

    private static InMemoryFeishuSecretStore Secrets()
    {
        var secrets = new InMemoryFeishuSecretStore();
        secrets.SetSecretAsync("cli_test", "app-secret").GetAwaiter().GetResult();
        return secrets;
    }

    private static FeishuProjectConfig CreateConfig(bool withProblemTable = false)
    {
        var tables = new List<FeishuTableBinding>
        {
            new()
            {
                AppToken = "bas_test",
                TableId = "tbl_req",
                Kind = TraceNodeKind.SystemRequirement,
                BusinessIdField = "Req ID",
                TitleField = "Title"
            }
        };
        if (withProblemTable)
        {
            tables.Add(new FeishuTableBinding
            {
                AppToken = "bas_test",
                TableId = "tbl_bug",
                Kind = TraceNodeKind.Problem,
                BusinessIdField = "Defect ID",
                TitleField = "Summary"
            });
        }

        return new FeishuProjectConfig { AppId = "cli_test", Tables = tables };
    }

    private static FeishuProjectConfig AddOwnerMapping(FeishuProjectConfig config) => config with
    {
        Tables =
        [
            config.Tables[0] with
            {
                AttributeFields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [TraceAttributeNames.Owner] = "Owner"
                }
            }
        ]
    };

    private static FeishuProjectConfig CreateAttributeConfig() => new()
    {
        AppId = "cli_test",
        Tables =
        [
            new FeishuTableBinding
            {
                AppToken = "bas_test",
                TableId = "tbl_req",
                Kind = TraceNodeKind.SystemRequirement,
                BusinessIdField = "Req ID",
                TitleField = "Title",
                LinkFields =
                [
                    new FeishuLinkField { Relation = TraceRelationKind.VerifiedBy, Field = "Verified by" }
                ],
                AttributeFields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [TraceAttributeNames.Owner] = "Owner",
                    [TraceAttributeNames.Status] = "Status",
                    [TraceAttributeNames.Verification] = "Verification"
                }
            },
            new FeishuTableBinding
            {
                AppToken = "bas_test",
                TableId = "tbl_test",
                Kind = TraceNodeKind.SystemQualificationTest,
                BusinessIdField = "Test ID",
                TitleField = "Name",
                AttributeFields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [TraceAttributeNames.Result] = "Test result"
                }
            }
        ]
    };

    private static object Record(string recordId, params (string Key, object? Value)[] fields)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in fields)
        {
            values[key] = value;
        }

        return new { record_id = recordId, fields = values };
    }

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };

    private static readonly Uri TestBaseAddress = new("https://feishu.test");

    private sealed class FakeServer : HttpMessageHandler
    {
        public Dictionary<string, List<object>> Records { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/tenant_access_token/internal", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(new
                {
                    code = 0,
                    msg = "ok",
                    tenant_access_token = "t-token",
                    expire = 7200
                }));
            }

            var tableId = ReadTableId(path);
            if (Failing.Contains(tableId))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(Json(new
            {
                code = 0,
                msg = "ok",
                data = new
                {
                    has_more = false,
                    page_token = string.Empty,
                    items = Records.TryGetValue(tableId, out var items) ? items : []
                }
            }));
        }

        private static string ReadTableId(string path)
        {
            const string marker = "/tables/";
            var start = path.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
            {
                return string.Empty;
            }

            start += marker.Length;
            var end = path.IndexOf('/', start);
            return end < 0 ? path[start..] : path[start..end];
        }
    }
}
