namespace AuditorCopilot.Core.Embeddings;

/// <summary>
/// Token counter used by <c>SubChunker</c> (D53). It MUST be the same tokenizer the embedder uses
/// (WordPiece/BertTokenizer for OnnxEmbedder) so "fits the window" is exact, not estimated (§4.3).
/// <c>OnnxEmbedder</c> implements both <see cref="IEmbedder"/> and this interface over one
/// tokenizer instance. Core tests supply a deterministic fake.
/// </summary>
public interface ITokenizer
{
    /// <summary>Number of tokens <paramref name="text"/> encodes to (including special tokens the
    /// embedder adds, so the count matches what the model actually sees up to truncation).</summary>
    int CountTokens(string text);
}
