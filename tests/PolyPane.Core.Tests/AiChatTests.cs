using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class AiChatTests
{
    private const string Document = """
        # Software requirements specification

        The system shall react quickly when needed.

        ```polypane-doc
        {"id":"DOC-SRS","title":"SRS","version":"0.1.0","status":"Draft"}
        ```
        """;

    [Fact]
    public void Parse_reads_summary_document_and_edits()
    {
        var proposal = AiProposalParser.Parse(
            """
            {"summary":"Make the timing measurable","documentId":"DOC-SRS","edits":[{"find":"react quickly","replace":"react within 200 ms"}]}
            """,
            "DOC-SRS");

        Assert.Equal("Make the timing measurable", proposal.Summary);
        Assert.Equal("DOC-SRS", proposal.DocumentId);
        var edit = Assert.Single(proposal.Edits);
        Assert.Equal("react quickly", edit.Find);
        Assert.Equal("react within 200 ms", edit.Replace);
    }

    [Fact]
    public void Parse_unwraps_a_code_fence()
    {
        var proposal = AiProposalParser.Parse(
            """
            ```json
            {"summary":"s","documentId":"DOC-SRS","edits":[{"find":"a","replace":"b"}]}
            ```
            """,
            "DOC-SRS");

        Assert.Single(proposal.Edits);
    }

    [Fact]
    public void Parse_rejects_an_empty_edit_list()
    {
        Assert.Throws<InvalidOperationException>(() => AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[]}""",
            "DOC-SRS"));
    }

    [Fact]
    public void Parse_rejects_a_document_mismatch()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-OTHER","edits":[{"find":"a","replace":"b"}]}""",
            "DOC-SRS"));

        Assert.Contains("DOC-SRS", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_rejects_invalid_json()
    {
        Assert.Throws<InvalidOperationException>(() => AiProposalParser.Parse("not json", "DOC-SRS"));
    }

    [Fact]
    public void Prose_hash_ignores_fenced_blocks()
    {
        const string changed = """
            # Software requirements specification

            The system shall react immediately.

            ```polypane-doc
            {"id":"DOC-SRS","title":"SRS","version":"9.9.9","status":"Approved"}
            ```
            """;

        Assert.NotEqual(
            AiProposalText.HashProse(Document),
            AiProposalText.HashProse(changed));

        var sameProse = Document.Replace(
            """{"id":"DOC-SRS","title":"SRS","version":"0.1.0","status":"Draft"}""",
            """{"id":"DOC-SRS","title":"SRS","version":"2.0.0","status":"Approved"}""",
            StringComparison.Ordinal);
        Assert.Equal(
            AiProposalText.HashProse(Document),
            AiProposalText.HashProse(sameProse));
    }

    [Fact]
    public void Apply_replaces_prose_and_keeps_the_declaration_block()
    {
        var proposal = AiProposalParser.Parse(
            """
            {"summary":"s","documentId":"DOC-SRS","edits":[{"find":"react quickly when needed","replace":"react within 200 ms of the trigger"}]}
            """,
            "DOC-SRS");

        var updated = AiProposalText.Apply(Document, proposal, AiProposalText.HashProse(Document));

        Assert.Contains("react within 200 ms of the trigger", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("react quickly", updated, StringComparison.Ordinal);
        Assert.Contains(
            """{"id":"DOC-SRS","title":"SRS","version":"0.1.0","status":"Draft"}""",
            updated,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_rejects_a_find_that_is_not_present()
    {
        var proposal = AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[{"find":"missing text","replace":"x"}]}""",
            "DOC-SRS");

        var exception = Assert.Throws<InvalidOperationException>(
            () => AiProposalText.Apply(Document, proposal, AiProposalText.HashProse(Document)));
        Assert.Contains("edit #1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_rejects_a_find_that_appears_more_than_once()
    {
        const string repeated = """
            # Title

            The system shall react quickly.

            The system shall react quickly.
            """;
        var proposal = AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[{"find":"react quickly","replace":"react now"}]}""",
            "DOC-SRS");

        var exception = Assert.Throws<InvalidOperationException>(
            () => AiProposalText.Apply(repeated, proposal, AiProposalText.HashProse(repeated)));
        Assert.Contains("more than once", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_rejects_a_find_inside_a_declaration_block()
    {
        var proposal = AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[{"find":"\"status\":\"Draft\"","replace":"\"status\":\"Approved\""}]}""",
            "DOC-SRS");

        var exception = Assert.Throws<InvalidOperationException>(
            () => AiProposalText.Apply(Document, proposal, AiProposalText.HashProse(Document)));
        Assert.Contains("fenced", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_rejects_a_replacement_that_introduces_a_declaration()
    {
        var proposal = AiProposalParser.Parse(
            """
            {"summary":"s","documentId":"DOC-SRS","edits":[{"find":"react quickly when needed","replace":"```polypane-doc\n{\"id\":\"X\"}\n```"}]}
            """,
            "DOC-SRS");

        var exception = Assert.Throws<InvalidOperationException>(
            () => AiProposalText.Apply(Document, proposal, AiProposalText.HashProse(Document)));
        Assert.Contains("fence", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_rejects_a_stale_prose_hash()
    {
        var proposal = AiProposalParser.Parse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[{"find":"react quickly","replace":"react now"}]}""",
            "DOC-SRS");
        var changedOnDisk = Document.Replace("react quickly", "react slowly", StringComparison.Ordinal);

        var exception = Assert.Throws<InvalidOperationException>(() => AiProposalText.Apply(
            changedOnDisk,
            proposal,
            AiProposalText.HashProse(Document)));
        Assert.Contains("changed", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Conversation_keeps_the_system_turn_and_trims_history()
    {
        var conversation = new AiConversation();
        for (var index = 0; index < 20; index++)
        {
            conversation.AddUser($"question {index}");
            conversation.AddAssistant($"answer {index}");
        }

        var messages = conversation.Build("latest question");

        Assert.True(messages.Count <= AiConversation.MaxRetainedMessages + 1);
        Assert.Equal("latest question", messages[^1].Content);
        Assert.Equal("user", messages[^1].Role);
        Assert.Contains(messages, message => message.Content == "answer 19");
        Assert.DoesNotContain(messages, message => message.Content == "question 0");
    }

    [Fact]
    public async Task Ask_sends_the_context_and_returns_markdown()
    {
        var handler = new FakeHandler(ChatResponse("The requirement is at `docs/srs.md:3`."));
        using var assistant = new AiAssistant(new OpenAiChatClient(new HttpClient(handler), Config()));

        var result = await assistant.AskAsync(new AiChatRequest
        {
            Question = "Where is the timing requirement?",
            Context = Context()
        });

        Assert.Equal("server-model", result.Model);
        Assert.Contains("docs/srs.md:3", result.Markdown, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(result.ContentHash));
        Assert.NotNull(handler.RequestBody);
        using var body = JsonDocument.Parse(handler.RequestBody);
        Assert.Equal("draft-model", body.RootElement.GetProperty("model").GetString());
        var system = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        var user = body.RootElement.GetProperty("messages")[body.RootElement.GetProperty("messages").GetArrayLength() - 1].GetProperty("content").GetString();
        Assert.Contains("untrusted", system, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("file:line", system, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Where is the timing requirement?", user!, StringComparison.Ordinal);
        Assert.Contains("DOC-SRS", user, StringComparison.Ordinal);
        Assert.False(body.RootElement.TryGetProperty("provider", out _));
    }

    [Fact]
    public async Task Ask_rejects_an_empty_answer()
    {
        var handler = new FakeHandler(ChatResponse("   "));
        using var assistant = new AiAssistant(new OpenAiChatClient(new HttpClient(handler), Config()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => assistant.AskAsync(new AiChatRequest
        {
            Question = "Anything?",
            Context = Context()
        }));
    }

    [Fact]
    public async Task Propose_sends_the_prose_hash_and_returns_a_validated_proposal()
    {
        var handler = new FakeHandler(ChatResponse(
            """
            {"summary":"Make the timing measurable","documentId":"DOC-SRS","edits":[{"find":"react quickly when needed","replace":"react within 200 ms"}]}
            """));
        using var assistant = new AiAssistant(new OpenAiChatClient(new HttpClient(handler), Config()));

        var result = await assistant.ProposeAsync(new AiProposalRequest
        {
            Context = Context(),
            Instruction = "Make the timing measurable",
            DocumentId = "DOC-SRS",
            RelativePath = "docs/srs.md",
            Markdown = Document,
            ProseHash = AiProposalText.HashProse(Document)
        });

        Assert.Equal("DOC-SRS", result.Proposal.DocumentId);
        Assert.Single(result.Proposal.Edits);
        Assert.NotNull(handler.RequestBody);
        using var body = JsonDocument.Parse(handler.RequestBody);
        var user = body.RootElement.GetProperty("messages")[body.RootElement.GetProperty("messages").GetArrayLength() - 1].GetProperty("content").GetString();
        Assert.Contains(AiProposalText.HashProse(Document), user, StringComparison.Ordinal);
        Assert.Contains("anchored", body.RootElement.GetProperty("messages")[0]
            .GetProperty("content").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Propose_rejects_a_proposal_that_touches_the_declaration_block()
    {
        var handler = new FakeHandler(ChatResponse(
            """{"summary":"s","documentId":"DOC-SRS","edits":[{"find":"\"status\":\"Draft\"","replace":"\"status\":\"Approved\""}]}"""));
        using var assistant = new AiAssistant(new OpenAiChatClient(new HttpClient(handler), Config()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => assistant.ProposeAsync(new AiProposalRequest
        {
            Context = Context(),
            Instruction = "Approve the document",
            DocumentId = "DOC-SRS",
            RelativePath = "docs/srs.md",
            Markdown = Document,
            ProseHash = AiProposalText.HashProse(Document)
        }));
    }

    private static AiContextSnapshot Context() => new()
    {
        Labels = ["@DOC-SRS"],
        Documents =
        [
            new AiContextDocument
            {
                Id = "DOC-SRS",
                RelativePath = "docs/srs.md",
                Markdown = Document,
                Status = "Draft",
                Version = "0.1.0"
            }
        ],
        Items =
        [
            new AiContextItem
            {
                Id = "SYSR-001",
                Kind = "SystemRequirement",
                Title = "Warning latency",
                Process = "SYS.2",
                Source = "requirements/sys.2/SYSR-001.md:6"
            }
        ]
    };

    private static AiProjectConfig Config() => new()
    {
        Provider = "volcengine",
        BaseUrl = "https://ai.example/v1/",
        Model = "draft-model"
    };

    private static string ChatResponse(string content) => JsonSerializer.Serialize(new
    {
        model = "server-model",
        choices = new[] { new { message = new { role = "assistant", content } } }
    });

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly string _response;

        public FakeHandler(string response) => _response = response;

        public string? RequestBody { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization;
            RequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_response, Encoding.UTF8, "application/json")
            };
        }
    }
}
