using System.Net;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FeishuDocumentTests
{
    [Fact]
    public async Task Blocks_are_flattened_with_kind_depth_and_preview()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Brake spec");
        server.Blocks["doc-1"] =
        [
            Page("page", ["h1", "t1", "l1"]),
            Text("h1", "page", 3, "Brake requirements"),
            Text("t1", "page", 2, "The brake system shall stop the car."),
            Text("l1", "page", 12, "Anti-lock control", ["t2"]),
            Text("t2", "l1", 2, "Anti-lock is mandatory.")
        ];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);

        var result = await service.ReadAsync(Config("doc-1"));

        Assert.Empty(result.Problems);
        var snapshot = Assert.Single(result.Documents);
        Assert.Equal("Brake spec", snapshot.Title);
        Assert.Equal("rev-1", snapshot.RevisionId);
        Assert.Equal(4, snapshot.BlockCount);
        Assert.Equal(4, result.Stats.Blocks);
        Assert.Equal(1, result.Stats.Changed);

        var blocks = snapshot.Blocks;
        Assert.Equal(["h1", "t1", "l1", "t2"], blocks.Select(block => block.BlockId));
        Assert.Equal(FeishuBlockKind.Heading1, blocks[0].Kind);
        Assert.Equal(FeishuBlockKind.Bullet, blocks[2].Kind);
        Assert.Equal(1, blocks[2].ChildCount);
        Assert.Equal(0, blocks[2].Depth);
        Assert.Equal(1, blocks[3].Depth);

        var preview = snapshot.PreviewText.Split('\n');
        Assert.Equal("# Brake requirements", preview[0]);
        Assert.Equal("The brake system shall stop the car.", preview[1]);
        Assert.Equal("- Anti-lock control", preview[2]);
        Assert.Equal("  Anti-lock is mandatory.", preview[3]);

        var cache = await FeishuDocumentCache.LoadAsync(FeishuDocumentCache.GetPath(temp.Root));
        Assert.Equal(snapshot.BodySha256, cache.Find("doc-1")!.BodySha256);
    }

    [Fact]
    public async Task Paging_follows_page_tokens()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Paged");
        server.Blocks["doc-1"] = [Page("page", ["h1", "t1"]), Text("h1", "page", 3, "One"), Text("t1", "page", 2, "Two")];
        server.Paged = true;
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);

        var result = await service.ReadAsync(Config("doc-1"));

        Assert.Equal(2, Assert.Single(result.Documents).BlockCount);
        Assert.Equal(2, server.BlockRequests);
        Assert.True(server.SawPageToken);
    }

    [Fact]
    public async Task Body_hash_is_stable_and_changes_with_content_or_kind()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Brake spec");
        server.Blocks["doc-1"] = [Page("page", ["t1"]), Text("t1", "page", 2, "Stable text")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);

        var first = await service.ReadAsync(Config("doc-1"));
        var second = await service.ReadAsync(Config("doc-1"));

        var firstHash = Assert.Single(first.Documents).BodySha256;
        Assert.Equal(firstHash, Assert.Single(second.Documents).BodySha256);
        Assert.Equal(0, second.Stats.Changed);

        server.Blocks["doc-1"] = [Page("page", ["t1"]), Text("t1", "page", 3, "Stable text")];
        var third = await service.ReadAsync(Config("doc-1"));

        Assert.Equal(1, third.Stats.Changed);
        Assert.NotEqual(firstHash, Assert.Single(third.Documents).BodySha256);
    }

    [Fact]
    public async Task Deleting_the_cache_returns_to_unread()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Brake spec");
        server.Blocks["doc-1"] = [Page("page", ["t1"]), Text("t1", "page", 2, "Body")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);
        await service.ReadAsync(Config("doc-1"));

        var path = FeishuDocumentCache.GetPath(temp.Root);
        File.Delete(path);
        var reloaded = await FeishuDocumentCache.LoadAsync(path);
        Assert.Null(reloaded.Find("doc-1"));

        var second = await service.ReadAsync(Config("doc-1"));

        Assert.Equal(1, second.Stats.Changed);
        Assert.NotNull((await FeishuDocumentCache.LoadAsync(path)).Find("doc-1"));
    }

    [Fact]
    public async Task One_failed_document_keeps_the_others()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Good");
        server.Blocks["doc-1"] = [Page("page", ["t1"]), Text("t1", "page", 2, "Body")];
        server.AddDocument("doc-2", "Broken");
        server.Failing.Add("doc-2");
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);

        var result = await service.ReadAsync(Config("doc-1", "doc-2"));

        Assert.Equal("doc-1", Assert.Single(result.Documents).Token);
        Assert.Equal(1, result.Stats.Failed);
        Assert.Contains(result.Problems, problem => problem.Contains("doc-2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unknown_block_types_and_orphans_are_kept()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Odd");
        server.Blocks["doc-1"] =
        [
            Page("page", ["t1"]),
            Text("t1", "page", 2, "Known"),
            Text("x1", "missing-parent", 99, "Unknown block")
        ];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);

        var result = await service.ReadAsync(Config("doc-1"));

        var snapshot = Assert.Single(result.Documents);
        var unknown = Assert.Single(snapshot.Blocks, block => block.BlockId == "x1");
        Assert.Equal(FeishuBlockKind.Unknown, unknown.Kind);
        Assert.Equal(99, unknown.BlockType);
        Assert.Contains("Unknown block", snapshot.PreviewText, StringComparison.Ordinal);
        Assert.Contains(result.Problems, problem => problem.Contains("x1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Renamed_documents_are_reported_without_failing()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "New title");
        server.Blocks["doc-1"] = [Page("page", ["t1"]), Text("t1", "page", 2, "Body")];
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuDocumentService(client, Secrets(), temp.Root);
        var config = new FeishuProjectConfig
        {
            AppId = "cli_test",
            Documents = [new FeishuDocumentBinding { Token = "doc-1", Title = "Old title" }]
        };

        var result = await service.ReadAsync(config);

        Assert.Equal("New title", Assert.Single(result.Documents).Title);
        Assert.Contains(result.Problems, problem => problem.Contains("renamed", StringComparison.Ordinal));
    }

    [Fact]
    public void References_are_read_from_prose_and_skipped_in_code()
    {
        var document = new FeishuDocumentSnapshot
        {
            Token = "doc-1",
            Title = "Spec",
            RevisionId = "rev-1",
            BodySha256 = "seed",
            BlockCount = 2,
            FetchedAt = DateTimeOffset.UnixEpoch,
            Blocks =
            [
                new FeishuBlock("t1", FeishuBlockKind.Text, 2, 0, "见 [[SYS-1]] 与 [[SWE-2|控制器]]", 0),
                new FeishuBlock("c1", FeishuBlockKind.Code, 14, 0, "var x = [[NOPE]];", 0)
            ]
        };

        var references = FeishuDocumentReferences.Extract(document);

        Assert.Equal(2, references.Count);
        Assert.Equal("SYS-1", references[0].TargetId);
        Assert.Equal("feishu://doc-1#t1", references[0].Source.FilePath);
        Assert.Equal(1, references[0].Source.Line);
        Assert.Null(references[0].OwnerId);
        Assert.Equal("[[SYS-1]]", references[0].RawText);
        Assert.Equal("SWE-2", references[1].TargetId);
        Assert.Equal("控制器", references[1].Label);
    }

    [Fact]
    public async Task Sync_merges_document_references_into_the_graph()
    {
        using var temp = new TempDirectory();
        var server = new DocxFakeServer();
        server.AddDocument("doc-1", "Brake spec");
        server.Blocks["doc-1"] =
        [
            Page("page", ["t1"]),
            Text("t1", "page", 2, "The brake item [[SYS-1]] supersedes [[SYS-404]].")
        ];
        server.TableItems.Add(new
        {
            record_id = "rec-1",
            fields = new Dictionary<string, object?> { ["Req ID"] = "SYS-1", ["Title"] = "Brake" }
        });
        using var http = new HttpClient(server);
        using var client = new FeishuApiClient(http, TestBaseAddress);
        var service = new FeishuSyncService(client, Secrets(), temp.Root);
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
                }
            ],
            Documents = [new FeishuDocumentBinding { Token = "doc-1" }]
        };

        var result = await service.SyncAsync(config);

        Assert.NotNull(result.Documents);
        Assert.Equal("doc-1", Assert.Single(result.Documents!.Documents).Token);
        Assert.Equal(2, result.Import.Scan.References.Count);
        var graph = TraceGraphBuilder.Build(result.Import.Scan);
        Assert.Equal(1, Assert.Single(result.Documents!.Documents).BlockCount);
        Assert.Equal(2, graph.InlineReferences.Count);
        var missing = Assert.Single(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.UnknownInlineReference);
        Assert.Contains("SYS-404", missing.Message, StringComparison.Ordinal);
        Assert.Contains(graph.Nodes, node => node.Id == "SYS-1");
    }

    [Fact]
    public async Task Evidence_package_lists_cloud_documents_without_copying_prose()
    {
        using var temp = new TempDirectory();
        var graph = TraceGraphBuilder.Build(new TraceScanResult
        {
            RootPath = temp.Root,
            Revision = "rev-1",
            Declarations =
            [
                new TraceDeclaration
                {
                    Id = "SYS-1",
                    Kind = TraceNodeKind.SystemRequirement,
                    Source = new TraceSourceLocation("req.md", 1),
                    Revision = "rev-1"
                }
            ]
        });
        var snapshot = new FeishuDocumentSnapshot
        {
            Token = "doc-1",
            Title = "Brake spec",
            RevisionId = "rev-9",
            BodySha256 = "abc123",
            BlockCount = 12,
            FetchedAt = DateTimeOffset.UnixEpoch,
            PreviewText = "secret prose",
            Blocks = [new FeishuBlock("b1", FeishuBlockKind.Text, 2, 0, "secret prose", 0)]
        };
        var store = new TraceEvidenceStore(temp.Root);

        var package = await store.CreateAsync(
            graph,
            "rev-1",
            null,
            DateTimeOffset.UnixEpoch,
            [],
            [snapshot]);

        Assert.Contains(package.Manifest.Files, file => file.Name == "feishu-documents.json");
        var json = await File.ReadAllTextAsync(Path.Combine(package.DirectoryPath, "feishu-documents.json"));
        Assert.Contains("doc-1", json, StringComparison.Ordinal);
        Assert.Contains("abc123", json, StringComparison.Ordinal);
        Assert.DoesNotContain("secret prose", json, StringComparison.Ordinal);
        Assert.True((await TraceEvidenceStore.VerifyAsync(package.DirectoryPath)).IsValid);

        var plain = await store.CreateAsync(graph, "rev-1", null, DateTimeOffset.UnixEpoch, []);
        Assert.DoesNotContain(plain.Manifest.Files, file => file.Name == "feishu-documents.json");
    }

    private static InMemoryFeishuSecretStore Secrets()
    {
        var secrets = new InMemoryFeishuSecretStore();
        secrets.SetSecretAsync("cli_test", "app-secret").GetAwaiter().GetResult();
        return secrets;
    }

    private static FeishuProjectConfig Config(params string[] tokens) => new()
    {
        AppId = "cli_test",
        Documents = [.. tokens.Select(token => new FeishuDocumentBinding { Token = token })]
    };

    private static readonly Uri TestBaseAddress = new("https://feishu.test");

    private static object Page(string blockId, string[] children) => new Dictionary<string, object?>
    {
        ["block_id"] = blockId,
        ["parent_id"] = null,
        ["block_type"] = 1,
        ["children"] = children
    };

    private static object Text(string blockId, string? parentId, int blockType, string text, string[]? children = null) =>
        new Dictionary<string, object?>
        {
            ["block_id"] = blockId,
            ["parent_id"] = parentId,
            ["block_type"] = blockType,
            ["children"] = children ?? [],
            ["text"] = text.Length == 0
                ? null
                : new { elements = new[] { new { text_run = new { content = text } } } }
        };

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };

    private sealed class DocxFakeServer : HttpMessageHandler
    {
        public Dictionary<string, string> Titles { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<object>> Blocks { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

        public List<object> TableItems { get; } = [];

        public bool Paged { get; set; }

        public int BlockRequests { get; private set; }

        public bool SawPageToken { get; private set; }

        public void AddDocument(string token, string title) => Titles[token] = title;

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

            var token = ReadDocumentToken(path);
            if (Failing.Contains(token))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            if (path.Contains("/bitable/", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(new
                {
                    code = 0,
                    msg = "ok",
                    data = new { has_more = false, page_token = string.Empty, items = TableItems }
                }));
            }

            if (!path.EndsWith("/blocks", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(new
                {
                    code = 0,
                    msg = "ok",
                    data = new
                    {
                        document = new
                        {
                            document_id = token,
                            revision_id = "rev-1",
                            title = Titles.TryGetValue(token, out var title) ? title : token
                        }
                    }
                }));
            }

            BlockRequests++;
            var items = Blocks.TryGetValue(token, out var blocks) ? blocks : [];
            var query = request.RequestUri.Query;
            if (Paged)
            {
                var second = query.Contains("page_token=p2", StringComparison.Ordinal);
                SawPageToken |= second;
                return Task.FromResult(Json(new
                {
                    code = 0,
                    msg = "ok",
                    data = second
                        ? new { has_more = false, page_token = string.Empty, items = items.Skip(1).ToArray() }
                        : new { has_more = true, page_token = "p2", items = items.Take(1).ToArray() }
                }));
            }

            return Task.FromResult(Json(new
            {
                code = 0,
                msg = "ok",
                data = new { has_more = false, page_token = string.Empty, items }
            }));
        }

        private static string ReadDocumentToken(string path)
        {
            const string marker = "/documents/";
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
