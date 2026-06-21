using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Llm;

/// <summary>
/// Gemini gateway using Google's native generateContent REST API directly.
/// Avoids the OpenAI-compat layer, which crashed on Gemini-specific finish
/// reasons (MALFORMED_FUNCTION_CALL) and mangled complex tool schemas.
/// </summary>
public sealed class GeminiLlmGateway(
    string apiKey,
    IOptions<LlmOptions> options,
    ILogger<GeminiLlmGateway> logger) : ILlmGateway
{
    static readonly HttpClient Http = new();
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    const string ApiBase = "https://generativelanguage.googleapis.com/v1beta/models";

    readonly LlmOptions _options = options.Value;

    public async Task<LlmTurnResult> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var maxTransient = Math.Max(0, _options.MaxRateLimitRetries);
        var transientTries = 0;
        var quickTries = 0;

        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
            try
            {
                return await CallAsync(request, timeout.Token);
            }
            catch (LlmTransientException ex) when (transientTries < maxTransient && !ct.IsCancellationRequested)
            {
                var delay = ComputeBackoff(ex.RetryAfterSeconds, transientTries);
                logger.LogWarning("Gemini transient error ({Msg}); backing off {Sec:F1}s (retry {N}/{Max})",
                    ex.Message, delay.TotalSeconds, transientTries + 1, maxTransient);
                transientTries++;
                await Task.Delay(delay, ct);
            }
            catch (LlmUnreachableException ex) when (ex is not LlmTransientException && quickTries < 1 && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Gemini call failed ({Msg}); one quick retry...", ex.Message);
                quickTries++;
                await Task.Delay(500, ct);
            }
        }
    }

    async Task<LlmTurnResult> CallAsync(LlmRequest request, CancellationToken ct)
    {
        var url = $"{ApiBase}/{request.ModelId}:generateContent?key={apiKey}";
        var body = BuildRequestBody(request);

        using var resp = await Http.PostAsJsonAsync(url, body, JsonOpts, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var status = (int)resp.StatusCode;
            var errText = await resp.Content.ReadAsStringAsync(ct);
            logger.LogWarning("Gemini HTTP {Status}: {Body}", status,
                errText.Length > 400 ? errText[..400] : errText);

            if (status is 429 or 500 or 502 or 503)
                throw new LlmTransientException($"Gemini HTTP {status}", TryGetRetryAfter(resp), null);

            throw new LlmUnreachableException($"Gemini API error (HTTP {status}): {errText}", null);
        }

        var result = await resp.Content.ReadFromJsonAsync<GeminiResponse>(JsonOpts, ct)
            ?? throw new LlmUnreachableException("Gemini returned null response", null);

        if (result.Candidates is not { Length: > 0 })
            throw new LlmUnreachableException("Gemini returned no candidates", null);

        var candidate = result.Candidates[0];

        if (candidate.FinishReason == "MALFORMED_FUNCTION_CALL")
        {
            logger.LogWarning("Gemini MALFORMED_FUNCTION_CALL on {Model}", request.ModelId);
            throw new LlmTransientException("Gemini MALFORMED_FUNCTION_CALL", null, null);
        }

        var toolCalls = new List<ToolCall>();
        string? text = null;

        foreach (var part in candidate.Content?.Parts ?? [])
        {
            if (part.FunctionCall is { } fc)
            {
                var argsJson = fc.Args.HasValue
                    ? JsonSerializer.Serialize(fc.Args.Value)
                    : "{}";
                toolCalls.Add(new ToolCall(Guid.NewGuid().ToString(), fc.Name, argsJson));
            }
            else if (!string.IsNullOrEmpty(part.Text))
            {
                text = text == null ? part.Text : text + part.Text;
            }
        }

        var usage = result.UsageMetadata is { } um
            ? ComputeUsage(request.ModelId, um.PromptTokenCount, um.CandidatesTokenCount)
            : TokenUsage.Zero;

        return new LlmTurnResult(toolCalls, text, usage);
    }

    static object BuildRequestBody(LlmRequest request)
    {
        var contents = BuildContents(request.Messages);

        object[]? toolsArr = null;
        object? toolConfig = null;
        if (request.Tools.Count > 0)
        {
            toolsArr =
            [
                new
                {
                    function_declarations = request.Tools.Select(t =>
                    {
                        JsonElement schema;
                        try { schema = JsonDocument.Parse(t.InputSchemaJson).RootElement; }
                        catch { schema = JsonDocument.Parse("{}").RootElement; }
                        // Gemini rejects JSON Schema keywords it doesn't know (additionalProperties,
                        // $schema, $defs, etc.). Strip them before sending.
                        var sanitized = SanitizeSchema(schema);
                        return new { name = t.Name, description = t.Description, parameters = sanitized };
                    }).ToArray()
                }
            ];
            toolConfig = new { function_calling_config = new { mode = "AUTO" } };
        }

        var body = new Dictionary<string, object>
        {
            ["system_instruction"] = new { parts = new[] { new { text = request.SystemPrompt } } },
            ["contents"] = contents,
        };
        if (toolsArr != null)   body["tools"]       = toolsArr;
        if (toolConfig != null) body["tool_config"] = toolConfig;
        return body;
    }

    // Convert LlmMessage history to Gemini contents, translating assistant tool-call
    // messages + their following user result messages into native functionCall /
    // functionResponse parts so Gemini sees a properly structured conversation.
    static List<object> BuildContents(IReadOnlyList<LlmMessage> messages)
    {
        var contents = new List<object>();
        var i = 0;
        while (i < messages.Count)
        {
            var msg = messages[i];

            if (msg.Role == "assistant" && TryParseToolCalls(msg.Content, out var calls) && calls.Count > 0)
            {
                contents.Add(new
                {
                    role = "model",
                    parts = calls.Select(c => (object)new
                    {
                        functionCall = new { name = c.ToolName, args = TryParseObject(c.ArgumentsJson) }
                    }).ToArray()
                });

                // Pair with the immediately following user (results) message
                if (i + 1 < messages.Count && messages[i + 1].Role == "user")
                {
                    i++;
                    var resultSegments = messages[i].Content.Split("\n---\n");
                    var responseParts = calls
                        .Zip(resultSegments, (call, res) => (object)new
                        {
                            functionResponse = new
                            {
                                name = call.ToolName,
                                response = new { result = res }
                            }
                        })
                        .ToList();
                    // Overflow segments (shouldn't happen normally)
                    if (resultSegments.Length > calls.Count)
                        responseParts.Add(new { text = string.Join("\n", resultSegments.Skip(calls.Count)) });

                    contents.Add(new { role = "user", parts = responseParts.ToArray() });
                }
                i++;
            }
            else
            {
                contents.Add(new
                {
                    role = msg.Role == "assistant" ? "model" : "user",
                    parts = new[] { new { text = msg.Content } }
                });
                i++;
            }
        }
        return contents;
    }

    static bool TryParseToolCalls(string content, out List<ToolCall> calls)
    {
        calls = [];
        try
        {
            var arr = JsonDocument.Parse(content).RootElement;
            if (arr.ValueKind != JsonValueKind.Array) return false;
            foreach (var el in arr.EnumerateArray())
            {
                var id   = el.TryGetProperty("Id",            out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString() : Guid.NewGuid().ToString();
                var name = el.TryGetProperty("ToolName",      out var nEl)  ? nEl.GetString()  : null;
                var args = el.TryGetProperty("ArgumentsJson", out var aEl)  ? aEl.GetString()  ?? "{}" : "{}";
                if (name != null) calls.Add(new ToolCall(id, name, args));
            }
            return calls.Count > 0;
        }
        catch { return false; }
    }

    static JsonElement? TryParseObject(string json)
    {
        try { return JsonDocument.Parse(json).RootElement; }
        catch { return null; }
    }

    static TimeSpan ComputeBackoff(int? retryAfterSeconds, int attempt)
    {
        if (retryAfterSeconds is int ra && ra > 0)
            return TimeSpan.FromSeconds(Math.Min(ra, 60));
        var seconds = Math.Min(2 * Math.Pow(2, attempt), 30);
        return TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble());
    }

    static int? TryGetRetryAfter(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("Retry-After", out var vals) &&
            int.TryParse(vals.FirstOrDefault(), out var secs))
            return secs;
        return null;
    }

    TokenUsage ComputeUsage(string modelId, int input, int output)
    {
        decimal cost = 0;
        if (_options.Pricing.TryGetValue(modelId, out var pricing))
            cost = (input / 1_000_000m) * pricing.InputPer1M
                 + (output / 1_000_000m) * pricing.OutputPer1M;
        return new TokenUsage(input, output, cost);
    }

    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            var url = $"{ApiBase}/{_options.ModelId}:generateContent?key={apiKey}";
            var body = new
            {
                contents = new[] { new { role = "user", parts = new[] { new { text = "hi" } } } }
            };
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(5));
            using var resp = await Http.PostAsJsonAsync(url, body, JsonOpts, probe.Token);
            return resp.IsSuccessStatusCode || (int)resp.StatusCode == 429;
        }
        catch { return false; }
    }

    // Gemini's function-declaration schema accepts a strict subset of JSON Schema.
    // Strip keywords it rejects so tool authors don't need to know Gemini's limits.
    static readonly HashSet<string> UnsupportedSchemaKeys = new(StringComparer.Ordinal)
    {
        "additionalProperties", "$schema", "$id", "$defs", "definitions",
        "if", "then", "else", "not", "allOf", "anyOf", "oneOf",
        "contentEncoding", "contentMediaType", "examples", "default",
    };

    static JsonElement SanitizeSchema(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            var buf = new System.Text.StringBuilder();
            using var w = new Utf8JsonWriter(new System.IO.MemoryStream());
            // Write to a MemoryStream via JsonWriter, return re-parsed element.
            var ms = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                WriteObject(writer, el);
            }
            ms.Position = 0;
            return JsonDocument.Parse(ms).RootElement.Clone();
        }
        if (el.ValueKind == JsonValueKind.Array)
        {
            var ms = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                WriteArray(writer, el);
            }
            ms.Position = 0;
            return JsonDocument.Parse(ms).RootElement.Clone();
        }
        return el;
    }

    static void WriteValue(Utf8JsonWriter w, JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object: WriteObject(w, el); break;
            case JsonValueKind.Array:  WriteArray(w, el);  break;
            default: el.WriteTo(w);                        break;
        }
    }

    static void WriteObject(Utf8JsonWriter w, JsonElement el)
    {
        w.WriteStartObject();
        foreach (var prop in el.EnumerateObject())
        {
            if (UnsupportedSchemaKeys.Contains(prop.Name)) continue;
            w.WritePropertyName(prop.Name);
            WriteValue(w, prop.Value);
        }
        w.WriteEndObject();
    }

    static void WriteArray(Utf8JsonWriter w, JsonElement el)
    {
        w.WriteStartArray();
        foreach (var item in el.EnumerateArray())
            WriteValue(w, item);
        w.WriteEndArray();
    }

    // ── Response DTOs ──────────────────────────────────────────────────────────

    sealed class GeminiResponse
    {
        public GeminiCandidate[]? Candidates       { get; set; }
        public GeminiUsageMetadata? UsageMetadata  { get; set; }
    }

    sealed class GeminiCandidate
    {
        public GeminiContent? Content    { get; set; }
        public string? FinishReason      { get; set; }
    }

    sealed class GeminiContent
    {
        public GeminiPart[]? Parts { get; set; }
    }

    sealed class GeminiPart
    {
        public string? Text                    { get; set; }
        public GeminiFunctionCall? FunctionCall { get; set; }
    }

    sealed class GeminiFunctionCall
    {
        public string Name         { get; set; } = "";
        public JsonElement? Args   { get; set; }
    }

    sealed class GeminiUsageMetadata
    {
        public int PromptTokenCount      { get; set; }
        public int CandidatesTokenCount  { get; set; }
    }
}
