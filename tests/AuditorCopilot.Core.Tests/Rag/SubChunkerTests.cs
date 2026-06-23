using AuditorCopilot.Core.Rag;

namespace AuditorCopilot.Core.Tests.Rag;

public sealed class SubChunkerTests
{
    static Chunk Parent(string text) =>
        new("p1", null, ChunkLevel.Parent, 0, 1, 1, null, "4.2", text, new WordTokenizer().CountTokens(text));

    [Fact]
    public void ShortParent_YieldsSingleChildEqualToParent()
    {
        var parent = Parent("the lessee may terminate this lease");
        var children = new SubChunker(new WordTokenizer(), chunkSize: 256, chunkOverlap: 32).Split(parent);

        var child = Assert.Single(children);
        Assert.Equal(parent.Text, child.Text);
        Assert.Equal("p1", child.ParentId);
        Assert.Equal(ChunkLevel.Child, child.Level);
    }

    [Fact]
    public void LongParent_SplitsIntoMultipleOverlappingChildren_NoneExceedWindow()
    {
        // 60 words; window 10, overlap 3 → several children.
        var words = Enumerable.Range(0, 60).Select(i => "w" + i);
        var parent = Parent(string.Join(' ', words));
        var tok = new WordTokenizer();
        var children = new SubChunker(tok, chunkSize: 10, chunkOverlap: 3).Split(parent);

        Assert.True(children.Count >= 2);
        Assert.All(children, c => Assert.True(c.TokenCount <= 10, $"child had {c.TokenCount} tokens"));

        // Overlap: the last words of child[0] reappear at the start of child[1].
        var first = children[0].Text.Split(' ');
        var second = children[1].Text.Split(' ');
        Assert.Contains(first[^1], second);
    }

    [Fact]
    public void ChildrenCoverParent_InOrder()
    {
        var parent = Parent(string.Join(' ', Enumerable.Range(0, 40).Select(i => "t" + i)));
        var children = new SubChunker(new WordTokenizer(), 8, 2).Split(parent);
        Assert.Equal("t0", children[0].Text.Split(' ')[0]);
        Assert.Contains("t39", children[^1].Text);
        for (var i = 0; i < children.Count; i++) Assert.Equal(i, children[i].Ordinal);
    }

    [Fact]
    public void Deterministic_SameParentSameChildren()
    {
        var parent = Parent(string.Join(' ', Enumerable.Range(0, 50).Select(i => "x" + i)));
        var a = new SubChunker(new WordTokenizer(), 9, 2).Split(parent).Select(c => c.Text);
        var b = new SubChunker(new WordTokenizer(), 9, 2).Split(parent).Select(c => c.Text);
        Assert.Equal(a, b);
    }
}
