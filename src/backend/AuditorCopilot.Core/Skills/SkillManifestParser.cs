using System.Security.Cryptography;
using System.Text;

namespace AuditorCopilot.Core.Skills;

/// <summary>
/// Own parser for a <c>SKILL.md</c> (D63, §3.3 — no framework dependency): splits the leading
/// <c>---</c>-fenced YAML frontmatter from the markdown body. Required keys: <c>name</c>,
/// <c>description</c> (both non-empty) → else the skill is rejected (returns null + a reason).
/// The body after the closing fence is the instructions text; the hash is SHA-256 of that body.
/// </summary>
public static class SkillManifestParser
{
    public sealed record ParseResult(Skill? Skill, string? RejectionReason)
    {
        public bool Ok => Skill is not null;
    }

    /// <summary>
    /// Parses raw <c>SKILL.md</c> content. <paramref name="folderName"/> seeds the kebab-cased id (the
    /// caller namespaces it by scope). Sibling resource paths are recorded as-is (not loaded).
    /// </summary>
    public static ParseResult Parse(
        string rawContent,
        SkillScope scope,
        string folderName,
        string folderPath,
        IReadOnlyList<string>? referencePaths = null,
        IReadOnlyList<string>? templatePaths = null,
        IReadOnlyList<string>? scriptPaths = null)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return new ParseResult(null, "SKILL.md is empty");

        // Normalize line endings so the frontmatter fence detection is platform-independent.
        var text = rawContent.Replace("\r\n", "\n").Replace("\r", "\n");

        if (!TrySplitFrontmatter(text, out var frontmatter, out var body))
            return new ParseResult(null, "missing YAML frontmatter fenced by '---'");

        var fields = ParseFrontmatter(frontmatter);

        if (!fields.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
            return new ParseResult(null, "frontmatter is missing a non-empty 'name'");
        if (!fields.TryGetValue("description", out var description) || string.IsNullOrWhiteSpace(description))
            return new ParseResult(null, "frontmatter is missing a non-empty 'description'");

        var knowledgeTier = fields.TryGetValue("knowledge_tier", out var kt) && !string.IsNullOrWhiteSpace(kt)
            ? kt.Trim()
            : null;

        var instructions = body.Trim();
        var instructionsHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(instructions))).ToLowerInvariant();

        var id = $"{scope.ToWire()}:{Kebab(folderName)}";

        var skill = new Skill(
            id,
            name.Trim(),
            description.Trim(),
            scope,
            instructions,
            instructionsHash,
            knowledgeTier,
            folderPath,
            referencePaths ?? [],
            templatePaths ?? [],
            scriptPaths ?? []);

        return new ParseResult(skill, null);
    }

    static bool TrySplitFrontmatter(string text, out string frontmatter, out string body)
    {
        frontmatter = "";
        body = "";
        // Must start with a '---' fence on the first line.
        if (!text.StartsWith("---\n", StringComparison.Ordinal) && text != "---")
            return false;

        var rest = text["---\n".Length..];
        var closeIdx = rest.IndexOf("\n---", StringComparison.Ordinal);
        if (closeIdx < 0)
            return false;

        frontmatter = rest[..closeIdx];
        // body starts after the closing fence line (skip past "\n---" then to end of that line).
        var afterFence = rest[(closeIdx + "\n---".Length)..];
        var nl = afterFence.IndexOf('\n');
        body = nl >= 0 ? afterFence[(nl + 1)..] : "";
        return true;
    }

    static Dictionary<string, string> ParseFrontmatter(string frontmatter)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in frontmatter.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            // Strip an inline comment for scalar values (e.g. "global   # optional ...").
            var hash = value.IndexOf('#');
            if (hash > 0) value = value[..hash].Trim();
            // Strip surrounding quotes.
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                value = value[1..^1];
            fields[key] = value;
        }
        return fields;
    }

    static string Kebab(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Trim())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is ' ' or '_' or '-' or '.') sb.Append('-');
        }
        var kebab = sb.ToString().Trim('-');
        while (kebab.Contains("--", StringComparison.Ordinal))
            kebab = kebab.Replace("--", "-", StringComparison.Ordinal);
        return kebab.Length == 0 ? "skill" : kebab;
    }
}
