using AuditorCopilot.Core.Embeddings;
using AuditorCopilot.Core.Rag;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>
/// Local ONNX embedder (D52): all-MiniLM-L6-v2 (384-dim) via ONNX Runtime, WordPiece tokenization via
/// <see cref="BertTokenizer"/> over the model's shipped <c>vocab.txt</c>, mean-pool over non-padding
/// tokens + L2-normalize, hard truncation at 256 tokens. CPU-only, no network (§16.2). One
/// <see cref="InferenceSession"/> shared; inference calls are serialized (thread-safe). Implements both
/// <see cref="IEmbedder"/> and <see cref="ITokenizer"/> so SubChunker counts tokens with the same
/// tokenizer the embedder uses (§4.3).
/// </summary>
public sealed class OnnxEmbedder : IEmbedder, ITokenizer, IDisposable
{
    const int MaxTokens = 256;     // the model window; why we sub-chunk (D53)
    const int Dim = 384;

    readonly InferenceSession _session;
    readonly BertTokenizer _tokenizer;
    readonly IReadOnlyList<string> _inputNames;
    readonly object _lock = new();

    public int Dimension => Dim;
    public string ModelId => "all-MiniLM-L6-v2/384";

    public OnnxEmbedder(IOptions<RagOptions> options, ILogger<OnnxEmbedder> logger)
    {
        var opt = options.Value;
        var modelPath = opt.EmbeddingModelPath
            ?? throw new InvalidOperationException("Rag:EmbeddingModelPath is not set");
        var vocabPath = Path.Combine(Path.GetDirectoryName(modelPath)!, "vocab.txt");
        if (!File.Exists(modelPath)) throw new FileNotFoundException("ONNX model not found", modelPath);
        if (!File.Exists(vocabPath)) throw new FileNotFoundException("vocab.txt not found beside the model", vocabPath);

        _session = new InferenceSession(modelPath);
        _inputNames = _session.InputMetadata.Keys.ToList();
        using (var vocabStream = File.OpenRead(vocabPath))
            _tokenizer = BertTokenizer.Create(vocabStream);
        logger.LogInformation("OnnxEmbedder loaded {Model}; inputs=[{Inputs}]", ModelId, string.Join(",", _inputNames));
    }

    public int CountTokens(string text) => _tokenizer.CountTokens(text ?? "");

    public EmbeddingResult Embed(string text) => EmbedBatch([text ?? ""])[0];

    public IReadOnlyList<EmbeddingResult> EmbedBatch(IReadOnlyList<string> texts)
    {
        if (texts.Count == 0) return [];

        // Tokenize each text and truncate to the window (record whether it was truncated).
        var idLists = new List<long[]>(texts.Count);
        var truncated = new bool[texts.Count];
        for (var i = 0; i < texts.Count; i++)
        {
            var ids = _tokenizer.EncodeToIds(texts[i] ?? "").Select(x => (long)x).ToList();
            if (ids.Count > MaxTokens)
            {
                truncated[i] = true;
                // Keep the leading window but preserve the final [SEP] token.
                var sep = ids[^1];
                ids = ids.Take(MaxTokens - 1).Append(sep).ToList();
            }
            idLists.Add(ids.ToArray());
        }

        var maxLen = idLists.Max(a => a.Length);
        var batch = texts.Count;

        var inputIds = new DenseTensor<long>(new[] { batch, maxLen });
        var attentionMask = new DenseTensor<long>(new[] { batch, maxLen });
        var tokenTypeIds = new DenseTensor<long>(new[] { batch, maxLen });
        for (var b = 0; b < batch; b++)
        {
            var ids = idLists[b];
            for (var t = 0; t < maxLen; t++)
            {
                var has = t < ids.Length;
                inputIds[b, t] = has ? ids[t] : 0;
                attentionMask[b, t] = has ? 1 : 0;
                tokenTypeIds[b, t] = 0;
            }
        }

        var feeds = new List<NamedOnnxValue>();
        foreach (var name in _inputNames)
        {
            var lower = name.ToLowerInvariant();
            if (lower.Contains("attention")) feeds.Add(NamedOnnxValue.CreateFromTensor(name, attentionMask));
            else if (lower.Contains("token_type") || lower.Contains("segment")) feeds.Add(NamedOnnxValue.CreateFromTensor(name, tokenTypeIds));
            else feeds.Add(NamedOnnxValue.CreateFromTensor(name, inputIds));
        }

        lock (_lock)
        {
            using var results = _session.Run(feeds);
            var hidden = results.First().AsTensor<float>(); // [batch, seq, 384]
            var outputs = new EmbeddingResult[batch];
            for (var b = 0; b < batch; b++)
            {
                var pooled = MeanPool(hidden, b, idLists[b].Length);
                Normalize(pooled);
                outputs[b] = new EmbeddingResult(pooled, idLists[b].Length, truncated[b]);
            }
            return outputs;
        }
    }

    static float[] MeanPool(Tensor<float> hidden, int b, int realLen)
    {
        var dim = hidden.Dimensions[2];
        var vec = new float[dim];
        var count = Math.Max(1, realLen);
        for (var t = 0; t < realLen; t++)
            for (var d = 0; d < dim; d++)
                vec[d] += hidden[b, t, d];
        for (var d = 0; d < dim; d++) vec[d] /= count;
        return vec;
    }

    static void Normalize(float[] v)
    {
        double sum = 0;
        foreach (var x in v) sum += (double)x * x;
        var norm = Math.Sqrt(sum);
        if (norm <= 1e-12) return;
        for (var i = 0; i < v.Length; i++) v[i] = (float)(v[i] / norm);
    }

    public void Dispose() => _session.Dispose();
}
