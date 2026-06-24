using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Rag;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests.Rag;

public sealed class AnswerQuestionToolTests
{
    // ── Pure validation (back-verification against the run trace) ──

    static List<ToolCallTrace> TraceWith(params (string ChunkId, string File, int Page, string Tier)[] chunks)
    {
        var result = JsonSerializer.Serialize(new
        {
            chunks = chunks.Select(c => new
            {
                chunk_id = c.ChunkId, file = c.File, full_path = "/x/" + c.File,
                tier = c.Tier, page_start = c.Page, page_end = c.Page,
                heading = "4.2", snippet = "the lessee may terminate", suspicious = false,
            }),
        });
        return [new ToolCallTrace("call1", "search_documents", "{\"question\":\"q\"}", result, 5)];
    }

    [Fact]
    public void ValidCitation_InTrace_Succeeds()
    {
        var trace = TraceWith(("ch1", "lease.pdf", 4, "engagement"));
        var args = JsonSerializer.Serialize(new
        {
            answer_text = "Yes, the lease allows early termination.",
            citations = new[] { new { chunk_id = "ch1" } },
        });

        var outcome = AnswerQuestionTool.Validate(args, trace);

        Assert.Empty(outcome.Errors);
        Assert.NotNull(outcome.Result);
        var c = Assert.Single(outcome.Result!.Citations);
        Assert.Equal("lease.pdf", c.File);
        Assert.Equal(4, c.Page);
        Assert.Equal("engagement", c.Tier);
    }

    [Fact]
    public void ModelAssertedProvenance_IsOverwrittenWithTrustedValues()
    {
        var trace = TraceWith(("ch1", "lease.pdf", 4, "engagement"));
        // Model lies about file/page/tier; the trusted index values must win.
        var args = JsonSerializer.Serialize(new
        {
            answer_text = "Yes.",
            citations = new[] { new { chunk_id = "ch1", file = "fake.pdf", page = 99, tier = "global" } },
        });

        var c = Assert.Single(AnswerQuestionTool.Validate(args, trace).Result!.Citations);
        Assert.Equal("lease.pdf", c.File);
        Assert.Equal(4, c.Page);
        Assert.Equal("engagement", c.Tier);
    }

    [Fact]
    public void CitationNotInTrace_IsRejected()
    {
        var trace = TraceWith(("ch1", "lease.pdf", 4, "engagement"));
        var args = JsonSerializer.Serialize(new
        {
            answer_text = "Fabricated.",
            citations = new[] { new { chunk_id = "ghost" } },
        });

        var outcome = AnswerQuestionTool.Validate(args, trace);
        Assert.Null(outcome.Result);
        Assert.Contains(outcome.Errors, e => e.Contains("ghost"));
    }

    [Fact]
    public void ZeroCitations_IsRejected()
    {
        var args = JsonSerializer.Serialize(new { answer_text = "x", citations = Array.Empty<object>() });
        var outcome = AnswerQuestionTool.Validate(args, TraceWith(("ch1", "lease.pdf", 4, "engagement")));
        Assert.Null(outcome.Result);
        Assert.NotEmpty(outcome.Errors);
    }

    // ── End-to-end through the AgentRunner (mocked LLM gateway) ──

    static SelectionSchema Schema() => new(
        [new ColumnInfo("amount", "Amount", "D", "DECIMAL(28,2)", 0)], 1, "A1:D2", "Recon", "WP.xlsx");

    static AgentRunner Runner(ILlmGateway gateway) => new(
        new StubGatewayResolver(gateway), [], new ProposalValidator(NullLogger<ProposalValidator>.Instance),
        Options.Create(new AgentOptions()), NullLogger<AgentRunner>.Instance);

    async Task<SearchDocumentsTool> SearchToolAsync()
    {
        var emb = new FakeEmbedder();
        var idx = new InMemoryDocumentIndex("engagement");
        const string text = "the lessee may terminate this lease upon ninety days written notice";
        var chunks = new List<Chunk>
        {
            new("parent-1", null, ChunkLevel.Parent, 0, 4, 4, null, "4.2", text, emb.CountTokens(text)),
            new("child-1", "parent-1", ChunkLevel.Child, 0, 4, 4, null, "4.2", text, emb.CountTokens(text)),
        };
        await idx.UpsertAsync(new DocumentIndexEntry("f1", "/x/lease.pdf", "lease.pdf", "h", 6, "en", "engagement", emb.ModelId, 2),
            chunks, [emb.Embed(text).Vector], default);
        var retriever = new HybridRetriever(emb, [idx], Options.Create(new RagOptions()));
        return new SearchDocumentsTool(retriever, new SuspiciousContentDetector());
    }

    [Fact]
    public async Task UnstructuredQuery_SearchThenAnswer_ReachesAnswerReady()
    {
        var searchTool = await SearchToolAsync();
        var gateway = new ScriptedGateway([
            new LlmTurnResult([new ToolCall("c1", "search_documents",
                JsonSerializer.Serialize(new { question = "can the tenant terminate the lease early" }))], null, TokenUsage.Zero),
            new LlmTurnResult([new ToolCall("c2", "answer_question",
                JsonSerializer.Serialize(new
                {
                    answer_text = "Yes — the lease permits early termination under clause 4.2.",
                    citations = new[] { new { chunk_id = "parent-1" } },
                }))], null, TokenUsage.Zero),
        ]);

        var result = await Runner(gateway).RunAsync("run1", "Does the lease allow early termination?", Schema(), "m",
            null, null, CancellationToken.None, perRunTools: [searchTool]);

        Assert.Equal(RunStatus.AnswerReady, result.Status);
        Assert.NotNull(result.Answer);
        var c = Assert.Single(result.Answer!.Citations);
        Assert.Equal("parent-1", c.ChunkId);
        Assert.Equal("lease.pdf", c.File);   // re-derived from the index, not asserted by the model
        Assert.Equal("engagement", c.Tier);
    }

    [Fact]
    public async Task UnanswerableQuestion_AgentRefusesInPlainText_CompletedWithMessage()
    {
        var searchTool = await SearchToolAsync();
        var gateway = new ScriptedGateway([
            new LlmTurnResult([new ToolCall("c1", "search_documents",
                JsonSerializer.Serialize(new { question = "what is the CEO's home address" }))], null, TokenUsage.Zero),
            // No supporting passage → the agent replies in plain text (no answer_question call).
            new LlmTurnResult([], "No supporting source was found for that question.", TokenUsage.Zero),
        ]);

        var result = await Runner(gateway).RunAsync("run1", "What is the CEO's home address?", Schema(), "m",
            null, null, CancellationToken.None, perRunTools: [searchTool]);

        Assert.Equal(RunStatus.CompletedWithMessage, result.Status);
        Assert.Null(result.Answer);
        Assert.Contains("No supporting source", result.Message);
    }

    [Fact]
    public async Task FabricatedCitation_RepromptsThenHaltsMalformed()
    {
        var searchTool = await SearchToolAsync();
        // Three answer_question calls citing chunks never retrieved (distinct args avoid loop detection).
        var gateway = new ScriptedGateway([
            BadAnswer("bad-1"), BadAnswer("bad-2"), BadAnswer("bad-3"),
        ]);

        var result = await Runner(gateway).RunAsync("run1", "Q", Schema(), "m",
            null, null, CancellationToken.None, perRunTools: [searchTool]);

        Assert.Equal(RunStatus.HaltedMalformedOutput, result.Status);
    }

    static LlmTurnResult BadAnswer(string chunkId) => new(
        [new ToolCall("c-" + chunkId, "answer_question",
            JsonSerializer.Serialize(new { answer_text = "Fabricated " + chunkId, citations = new[] { new { chunk_id = chunkId } } }))],
        null, TokenUsage.Zero);
}
