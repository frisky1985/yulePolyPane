using System.Net;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FeishuReconcilerTests
{
    [Fact]
    public void Reconcile_names_remote_only_local_only_and_drifted_items()
    {
        var binding = Binding();
        var state = new FeishuSyncState();
        state.Store(binding, Record("rec1", """{"Req ID":"SYS-1","Title":"Power window"}"""), Declaration("SYS-1"));
        var fetch = FetchOf(Record("rec1", """{"Req ID":"SYS-1","Title":"Power window with anti-pinch"}"""),
            Record("rec2", """{"Req ID":"SYS-9","Title":"New item"}"""));
        var local = Graph(("SYS-1", "req-1.md"), ("SYS-5", "req-5.md"));

        var reconciliation = FeishuReconciler.Reconcile(local, state, fetch);

        var remoteOnly = Assert.Single(reconciliation.MissingLocally);
        Assert.Equal("SYS-9", remoteOnly.ItemId);
        Assert.Equal("tbl_req", remoteOnly.TableId);
        Assert.Equal("only-remote", remoteOnly.Difference);

        var localOnly = Assert.Single(reconciliation.MissingRemotely);
        Assert.Equal("SYS-5", localOnly.ItemId);
        Assert.Equal("only-local", localOnly.Difference);
        Assert.Contains("req-5.md", localOnly.Detail, StringComparison.Ordinal);

        var drift = Assert.Single(reconciliation.Drifted);
        Assert.Equal("SYS-1", drift.ItemId);
        Assert.Contains("Title", drift.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Req ID", drift.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Reconcile_skips_tables_that_could_not_be_read()
    {
        var state = new FeishuSyncState();
        state.Store(Binding(), Record("rec1", """{"Req ID":"SYS-1"}"""), Declaration("SYS-1"));
        var fetch = new FeishuFetchResult
        {
            Tables = [new FeishuTableFetch { Binding = Binding(), Failure = "HTTP 500." }]
        };

        var reconciliation = FeishuReconciler.Reconcile(Graph(("SYS-1", "req-1.md")), state, fetch);

        Assert.True(reconciliation.IsEmpty);
    }

    [Fact]
    public async Task Sync_reports_missing_items_and_keeps_the_audit_chain_valid()
    {
        using var temp = new TempDirectory();
        var server = new FeishuFakeServer();
        server.Records["tbl_req"] = [Record("rec1", """{"Req ID":"SYS-1","Title":"Power window"}""")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var result = await service.SyncAsync(CreateConfig(), Graph(("SYS-1", "req-1.md"), ("SYS-2", "req-2.md")));

        Assert.NotNull(result.Reconciliation);
        Assert.Equal("SYS-2", Assert.Single(result.Reconciliation!.Reconciliation.MissingRemotely).ItemId);
        Assert.Empty(result.Reconciliation.Reconciliation.MissingLocally);

        var stored = await FeishuReconciliationStore.LoadAsync(FeishuReconciliationStore.GetPath(temp.Root));
        Assert.NotNull(stored);
        Assert.Equal("SYS-2", Assert.Single(stored!.Reconciliation.MissingRemotely).ItemId);

        var audit = new TraceAuditLog(temp.Root);
        Assert.True((await audit.VerifyAsync()).IsValid);
        var entries = await audit.ReadAsync();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, entry => entry.Action == TraceAuditActions.FeishuSync);
        Assert.Contains(entries, entry => entry.Action == TraceAuditActions.FeishuReconcile);
        Assert.All(entries, entry => Assert.Equal(temp.Root, entry.Target));
    }

    [Fact]
    public async Task Drift_is_visible_on_the_sync_that_overwrites_the_snapshot()
    {
        using var temp = new TempDirectory();
        var server = new FeishuFakeServer();
        server.Records["tbl_req"] = [Record("rec1", """{"Req ID":"SYS-1","Title":"Power window"}""")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
        var local = Graph(("SYS-1", "req-1.md"));
        await service.SyncAsync(CreateConfig(), local);

        server.Records["tbl_req"] = [Record("rec1", """{"Req ID":"SYS-1","Title":"Power window with anti-pinch"}""")];
        var second = await service.SyncAsync(CreateConfig(), local);

        Assert.Equal(1, second.Stats.Updated);
        var drift = Assert.Single(second.Reconciliation!.Reconciliation.Drifted);
        Assert.Equal("SYS-1", drift.ItemId);
        Assert.Contains("Title", drift.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_without_a_local_graph_writes_no_reconciliation()
    {
        using var temp = new TempDirectory();
        var server = new FeishuFakeServer();
        server.Records["tbl_req"] = [Record("rec1", """{"Req ID":"SYS-1","Title":"Power window"}""")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);

        var result = await service.SyncAsync(CreateConfig());

        Assert.Null(result.Reconciliation);
        Assert.False(File.Exists(FeishuReconciliationStore.GetPath(temp.Root)));
        var entries = await new TraceAuditLog(temp.Root).ReadAsync();
        Assert.Equal(TraceAuditActions.FeishuSync, Assert.Single(entries).Action);
    }

    private static FeishuTableBinding Binding() => new()
    {
        AppToken = "bas_test",
        TableId = "tbl_req",
        Kind = TraceNodeKind.SystemRequirement,
        BusinessIdField = "Req ID",
        TitleField = "Title"
    };

    private static FeishuProjectConfig CreateConfig() => new()
    {
        AppId = "cli_test",
        Tables = [Binding()]
    };

    private static FeishuFetchResult FetchOf(params FeishuRecord[] records) => new()
    {
        Tables = [new FeishuTableFetch { Binding = Binding(), Records = records }]
    };

    private static FeishuRecord Record(string recordId, string json)
    {
        using var document = JsonDocument.Parse(json);
        return new FeishuRecord(recordId, document.RootElement.Clone());
    }

    private static TraceDeclaration Declaration(string id) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = id,
        Source = new TraceSourceLocation("feishu://bas_test/tbl_req", 1),
        Revision = "feishu:seed"
    };

    private static TraceGraph Graph(params (string Id, string Path)[] nodes) =>
        TraceGraphBuilder.Build(new TraceScanResult
        {
            RootPath = "/trace",
            Revision = "rev-1",
            Declarations =
            [
                .. nodes.Select(node => new TraceDeclaration
                {
                    Id = node.Id,
                    Kind = TraceNodeKind.SystemRequirement,
                    Title = node.Id,
                    Source = new TraceSourceLocation(node.Path, 1),
                    Revision = "rev-1"
                })
            ]
        });

    private static InMemoryFeishuSecretStore Secrets()
    {
        var secrets = new InMemoryFeishuSecretStore();
        secrets.SetSecretAsync("cli_test", "app-secret").GetAwaiter().GetResult();
        return secrets;
    }

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };

    private static readonly Uri TestBaseAddress = new("https://feishu.test");

    private sealed class FeishuFakeServer : HttpMessageHandler
    {
        public Dictionary<string, List<FeishuRecord>> Records { get; } = new(StringComparer.Ordinal);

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
            var items = (Records.TryGetValue(tableId, out var records) ? records : [])
                .Select(record => new { record_id = record.RecordId, fields = record.Fields })
                .ToArray();
            return Task.FromResult(Json(new
            {
                code = 0,
                msg = "ok",
                data = new
                {
                    has_more = false,
                    page_token = string.Empty,
                    items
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
