using System.Net;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FeishuConnectorTests
{
    [Fact]
    public async Task Tenant_token_is_requested_once_and_reused()
    {
        var handler = new FakeHandler((_, _) => Json(new
        {
            code = 0,
            msg = "ok",
            tenant_access_token = "t-cached",
            expire = 7200
        }));
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);

        var first = await client.GetTenantAccessTokenAsync("cli_test", "app-secret");
        var second = await client.GetTenantAccessTokenAsync("cli_test", "app-secret");

        Assert.Equal("t-cached", first);
        Assert.Equal(first, second);
        Assert.Single(handler.Requests);
        Assert.Equal("/open-apis/auth/v3/tenant_access_token/internal", handler.Requests[0].Path);
        Assert.DoesNotContain("app-secret", handler.Requests[0].Path);
    }

    [Fact]
    public async Task Importer_follows_page_tokens_and_resolves_linked_records()
    {
        var handler = new FakeHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/tenant_access_token/internal", StringComparison.Ordinal))
            {
                return Json(TokenResponse());
            }

            var query = request.RequestUri.Query;
            return query.Contains("page_token=p2", StringComparison.Ordinal)
                ? Json(RecordsResponse(
                    (false, string.Empty, [Record("rec3", new Dictionary<string, object?>
                    {
                        ["Req ID"] = "SYS-TEST-1",
                        ["Title"] = "System test"
                    })])))
                : Json(RecordsResponse(
                    (true, "p2", [
                        Record("rec1", new Dictionary<string, object?>
                        {
                            ["Req ID"] = "SYS-1",
                            ["Title"] = "Power window",
                            ["Allocated"] = new[] { new { record_ids = new[] { "rec2" }, table_id = "tbl_req" } }
                        }),
                        Record("rec2", new Dictionary<string, object?>
                        {
                            ["Req ID"] = "SWE-1",
                            ["Title"] = "Lift control"
                        })
                    ])));
        });
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var importer = new FeishuTraceImporter(client, Secrets());

        var result = await importer.ImportAsync(CreateConfig());

        Assert.Equal(3, result.Scan.Declarations.Count);
        var requirement = Assert.Single(result.Scan.Declarations, declaration => declaration.Id == "SYS-1");
        var link = Assert.Single(requirement.Links);
        Assert.Equal(TraceRelationKind.AllocatedTo, link.Kind);
        Assert.Equal("SWE-1", link.Target);
        Assert.Equal("SWE-1", result.RecordIds["rec2"]);
        Assert.Equal(2, handler.Requests.Count(request =>
            request.Method == HttpMethod.Get &&
            request.Path.EndsWith("/records", StringComparison.Ordinal)));
        Assert.Contains(handler.Requests, request => request.Query.Contains("page_token=p2", StringComparison.Ordinal));
        Assert.Equal(1, result.TableCount);
    }

    [Fact]
    public async Task Client_retries_a_rate_limited_request()
    {
        var handler = new FakeHandler((_, index) => index == 0
            ? TooManyRequests()
            : Json(RecordsResponse((false, string.Empty, [Record("rec1", new Dictionary<string, object?>
            {
                ["Req ID"] = "SYS-1"
            })]))));
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);

        var page = await client.ListRecordsAsync("t-token", "bas_test", "tbl_req");

        Assert.Single(page.Records);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Business_code_keeps_identity_when_the_record_id_changes()
    {
        var first = await ImportSingleAsync("rec-A");
        var second = await ImportSingleAsync("rec-B");

        var left = Assert.Single(first.Scan.Declarations);
        var right = Assert.Single(second.Scan.Declarations);
        Assert.Equal("req-1", left.Id);
        Assert.Equal("req-1", right.Id);
        Assert.Equal(left.Revision, right.Revision);
        Assert.NotEqual(first.RecordIds.Keys.Single(), second.RecordIds.Keys.Single());
    }

    [Fact]
    public async Task Importer_reports_missing_business_codes_and_unresolved_links()
    {
        var handler = new FakeHandler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/tenant_access_token/internal", StringComparison.Ordinal)
                ? Json(TokenResponse())
                : Json(RecordsResponse((false, string.Empty, [
                    Record("rec1", new Dictionary<string, object?>
                    {
                        ["Req ID"] = "SYS-1",
                        ["Allocated"] = new[] { new { record_ids = new[] { "rec-missing" } } }
                    }),
                    Record("rec2", new Dictionary<string, object?>
                    {
                        ["Title"] = "Record without a business code"
                    })
                ]))));
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var importer = new FeishuTraceImporter(client, Secrets());

        var result = await importer.ImportAsync(CreateConfig());

        Assert.Single(result.Scan.Declarations);
        Assert.Contains(result.Scan.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingId);
        Assert.Contains(result.Scan.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.DanglingTarget);
    }

    [Fact]
    public void Merge_keeps_edges_unique_and_reverse_queries_work()
    {
        var local = BuildGraph(
            Declaration("SYS-1", TraceNodeKind.SystemRequirement,
                new TraceLinkDeclaration(TraceRelationKind.AllocatedTo, "SWE-1")),
            Declaration("SWE-1", TraceNodeKind.SoftwareRequirement));
        var remote = BuildGraph(
            Declaration("SYS-1", TraceNodeKind.SystemRequirement,
                new TraceLinkDeclaration(TraceRelationKind.AllocatedTo, "SWE-1")),
            Declaration("SWE-1", TraceNodeKind.SoftwareRequirement,
                new TraceLinkDeclaration(TraceRelationKind.Implements, "CODE-1")),
            Declaration("CODE-1", TraceNodeKind.CodeUnit));

        var merged = TraceGraphMerger.Merge(local, remote);

        Assert.Equal(2, merged.Relations.Count);
        Assert.Equal(
            merged.Relations.Count,
            merged.Relations.Select(relation => (relation.From, relation.To, relation.Kind)).Distinct().Count());
        var upstream = Assert.Single(merged.GetDirectUpstream("SWE-1"));
        Assert.Equal("SYS-1", upstream.Start.Id);
        Assert.Equal("CODE-1", Assert.Single(merged.GetDirectDownstream("SWE-1")).End.Id);
    }

    [Fact]
    public async Task Requirement_and_defect_tables_are_imported_as_two_bindings()
    {
        var config = new FeishuProjectConfig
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
                    TitleField = "Title"
                },
                new FeishuTableBinding
                {
                    AppToken = "bas_test",
                    TableId = "tbl_bug",
                    Kind = TraceNodeKind.Problem,
                    BusinessIdField = "Defect ID",
                    TitleField = "Summary",
                    LinkFields =
                    [
                        new FeishuLinkField
                        {
                            Relation = TraceRelationKind.Affects,
                            Field = "Affects requirement"
                        }
                    ]
                }
            ]
        };
        var handler = new FakeHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/tenant_access_token/internal", StringComparison.Ordinal))
            {
                return Json(TokenResponse());
            }

            return path.Contains("/tables/tbl_bug/", StringComparison.Ordinal)
                ? Json(RecordsResponse((false, string.Empty, [
                    Record("rec-bug", new Dictionary<string, object?>
                    {
                        ["Defect ID"] = "BUG-001",
                        ["Summary"] = "Window jams",
                        ["Affects requirement"] = new[] { new { record_ids = new[] { "rec-req" } } }
                    })
                ])))
                : Json(RecordsResponse((false, string.Empty, [
                    Record("rec-req", new Dictionary<string, object?>
                    {
                        ["Req ID"] = "REQ-001",
                        ["Title"] = "Power window"
                    })
                ])));
        });
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var importer = new FeishuTraceImporter(client, Secrets());

        var result = await importer.ImportAsync(config);
        var graph = TraceGraphBuilder.Build(result.Scan);

        Assert.Equal(2, result.TableCount);
        Assert.Equal(TraceNodeKind.SystemRequirement, graph.Nodes.Single(node => node.Id == "REQ-001").Kind);
        Assert.Equal(TraceNodeKind.Problem, graph.Nodes.Single(node => node.Id == "BUG-001").Kind);
        var relation = Assert.Single(graph.Relations);
        Assert.Equal(("BUG-001", "REQ-001", TraceRelationKind.Affects),
            (relation.From, relation.To, relation.Kind));
        Assert.Equal("BUG-001", Assert.Single(graph.GetDirectUpstream("REQ-001")).Start.Id);
    }

    [Fact]
    public async Task Config_round_trips_without_persisting_secrets()
    {
        using var temp = new TempDirectory();
        var path = FeishuProjectConfigStore.GetConfigPath(temp.Root);

        await FeishuProjectConfigStore.SaveAsync(path, CreateConfig());
        var loaded = await FeishuProjectConfigStore.LoadAsync(path);

        Assert.Equal(Path.Combine(temp.Root, ".polypane", "trace", "feishu.json"), path);
        Assert.Equal("cli_test", loaded.AppId);
        var binding = Assert.Single(loaded.Tables);
        Assert.Equal(TraceNodeKind.SystemRequirement, binding.Kind);
        Assert.Equal("Req ID", binding.BusinessIdField);
        Assert.Equal(TraceRelationKind.AllocatedTo, Assert.Single(binding.LinkFields).Relation);
        var json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);

        var secrets = new InMemoryFeishuSecretStore();
        await secrets.SetSecretAsync("cli_test", "app-secret");
        Assert.Equal("app-secret", await secrets.GetSecretAsync("cli_test"));
        await secrets.RemoveSecretAsync("cli_test");
        Assert.Null(await secrets.GetSecretAsync("cli_test"));
    }

    [Fact]
    public async Task Client_rejects_page_sizes_and_batches_above_the_documented_limits()
    {
        using var http = new HttpClient(new FakeHandler((_, _) => Json(Array.Empty<object>())));
        using var client = new FeishuApiClient(http, TestBaseAddress);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.ListRecordsAsync("t", "bas", "tbl", pageSize: 501));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.BatchGetRecordsAsync("t", "bas", "tbl", Enumerable.Range(0, 101).Select(index => $"rec{index}").ToArray()));
    }

    private static async Task<FeishuImportResult> ImportSingleAsync(string recordId)
    {
        var handler = new FakeHandler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/tenant_access_token/internal", StringComparison.Ordinal)
                ? Json(TokenResponse())
                : Json(RecordsResponse((false, string.Empty, [Record(recordId, new Dictionary<string, object?>
                {
                    ["Req ID"] = "req-1",
                    ["Title"] = "Window lift"
                })]))));
        using var http = new HttpClient(handler);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var importer = new FeishuTraceImporter(client, Secrets());
        return await importer.ImportAsync(CreateConfig());
    }

    private static InMemoryFeishuSecretStore Secrets()
    {
        var secrets = new InMemoryFeishuSecretStore();
        secrets.SetSecretAsync("cli_test", "app-secret").GetAwaiter().GetResult();
        return secrets;
    }

    private static FeishuProjectConfig CreateConfig() => new()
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
                    new FeishuLinkField
                    {
                        Relation = TraceRelationKind.AllocatedTo,
                        Field = "Allocated"
                    }
                ]
            }
        ]
    };

    private static TraceGraph BuildGraph(params TraceDeclaration[] declarations) =>
        TraceGraphBuilder.Build(new TraceScanResult
        {
            RootPath = "/trace",
            Revision = "rev-1",
            Declarations = declarations
        });

    private static TraceDeclaration Declaration(
        string id,
        TraceNodeKind kind,
        params TraceLinkDeclaration[] links) => new()
    {
        Id = id,
        Kind = kind,
        Links = links,
        Source = new TraceSourceLocation($"{id}.md", 1),
        Revision = "rev-1"
    };

    private static object TokenResponse() => new
    {
        code = 0,
        msg = "ok",
        tenant_access_token = "t-token",
        expire = 7200
    };

    private static object RecordsResponse(
        (bool HasMore, string PageToken, object[] Items) page) => new
    {
        code = 0,
        msg = "ok",
        data = new
        {
            has_more = page.HasMore,
            page_token = page.PageToken,
            items = page.Items
        }
    };

    private static object Record(string recordId, Dictionary<string, object?> fields) => new
    {
        record_id = recordId,
        fields
    };

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json")
    };

    private static HttpResponseMessage TooManyRequests()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("x-ogw-ratelimit-reset", "0");
        return response;
    }

    private static readonly Uri TestBaseAddress = new("https://feishu.test");

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
        private int _index;

        public FakeHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<RequestInfo> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new RequestInfo(
                request.Method,
                request.RequestUri!.AbsolutePath,
                request.RequestUri.Query,
                request.Headers.Authorization?.ToString()));
            return Task.FromResult(_respond(request, _index++));
        }
    }

    private sealed record RequestInfo(HttpMethod Method, string Path, string Query, string? Authorization);
}
