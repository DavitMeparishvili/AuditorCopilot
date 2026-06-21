using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>
/// OpenXML .docx template merge engine (§4.2, D31, D32).
/// Performs a run-consolidation pass before replacement so placeholders split
/// across Word's internal run boundaries are correctly detected and replaced.
/// </summary>
public sealed class TemplateEngine
{
    static readonly Regex PlaceholderRegex =
        new(@"\{\{([A-Za-z][A-Za-z0-9_]*)\}\}", RegexOptions.Compiled);

    /// <summary>
    /// Scans the template for all {{FieldName}} placeholder names.
    /// Returns an alphabetically-ordered set for determinism (D35).
    /// Concatenates text across run boundaries so split tokens are detected.
    /// </summary>
    public IReadOnlySet<string> GetPlaceholders(string templatePath)
    {
        using var doc = WordprocessingDocument.Open(templatePath, isEditable: false);
        var allText = ConcatenateBodyText(doc);
        return ExtractPlaceholderNames(allText);
    }

    /// <summary>
    /// Generates one .docx by merging fields into a copy of the template.
    /// Never modifies the source template file.
    /// </summary>
    /// <exception cref="TemplateValidationException">When a required placeholder is missing from fields.</exception>
    public string Generate(
        string templatePath,
        IReadOnlyDictionary<string, string> fields,
        string outputPath)
    {
        // 1. Validate: every placeholder in the template must exist in fields.
        var required = GetPlaceholders(templatePath);
        var missing = required.Except(fields.Keys).OrderBy(k => k).ToList();
        if (missing.Count > 0)
            throw new TemplateValidationException(
                $"Missing merge fields: {string.Join(", ", missing)}");

        // 2. Copy template to outputPath — never modify the original.
        File.Copy(templatePath, outputPath, overwrite: true);

        // 3. Open the copy for editing.
        using var doc = WordprocessingDocument.Open(outputPath, isEditable: true);
        var body = doc.MainDocumentPart!.Document.Body!;

        // 4. Run-consolidation pass: merge adjacent runs with identical rPr per paragraph.
        foreach (var para in body.Descendants<Paragraph>())
            ConsolidateRuns(para);

        // Also consolidate headers/footers so replacements work everywhere.
        foreach (var hp in doc.MainDocumentPart.HeaderParts)
            foreach (var para in hp.RootElement!.Descendants<Paragraph>())
                ConsolidateRuns(para);
        foreach (var fp in doc.MainDocumentPart.FooterParts)
            foreach (var para in fp.RootElement!.Descendants<Paragraph>())
                ConsolidateRuns(para);

        // 5. Replace {{FieldName}} in every <w:t> text node across all parts.
        foreach (var part in AllTextParts(doc))
        {
            // Snapshot the list to avoid modifying-while-iterating.
            var textNodes = part.RootElement!.Descendants<Text>().ToList();
            foreach (var textNode in textNodes)
            {
                var value = textNode.Text;
                foreach (var (key, val) in fields)
                    value = value.Replace($"{{{{{key}}}}}", val, StringComparison.Ordinal);
                if (!ReferenceEquals(value, textNode.Text))
                {
                    textNode.Text = value;
                    textNode.Space = SpaceProcessingModeValues.Preserve;
                }
            }
        }

        // 6. Save.
        doc.MainDocumentPart.Document.Save();
        return outputPath;
    }

    // Merge adjacent <w:r> elements in a paragraph whose <w:rPr> XML is identical (or both absent).
    // Preserves non-run elements (bookmarks, field codes, etc.) as merge barriers.
    // Idempotent — safe to call multiple times.
    internal static void ConsolidateRuns(Paragraph para)
    {
        bool changed;
        do
        {
            changed = false;
            var children = para.ChildElements.ToList();
            for (var i = 0; i < children.Count - 1; i++)
            {
                if (children[i] is not Run r1 || children[i + 1] is not Run r2)
                    continue;

                // Only merge if the two runs are strictly adjacent in the paragraph.
                if (!HaveSameRpr(r1, r2))
                    continue;

                var t1 = r1.GetFirstChild<Text>();
                var t2 = r2.GetFirstChild<Text>();
                if (t1 == null && t2 == null)
                {
                    r2.Remove();
                    changed = true;
                    break;
                }

                var merged = (t1?.Text ?? "") + (t2?.Text ?? "");
                if (t1 == null)
                {
                    r1.AppendChild(new Text(merged) { Space = SpaceProcessingModeValues.Preserve });
                }
                else
                {
                    t1.Text = merged;
                    t1.Space = SpaceProcessingModeValues.Preserve;
                }
                r2.Remove();
                changed = true;
                break; // restart scan from the beginning
            }
        } while (changed);
    }

    // Yields MainDocumentPart, all HeaderParts, and all FooterParts.
    private static IEnumerable<OpenXmlPart> AllTextParts(WordprocessingDocument doc)
    {
        yield return doc.MainDocumentPart!;
        foreach (var hp in doc.MainDocumentPart!.HeaderParts)
            yield return hp;
        foreach (var fp in doc.MainDocumentPart.FooterParts)
            yield return fp;
    }

    // Concatenate all <w:t> text across the document (ignoring run boundaries)
    // so split tokens like {{Acc / ountName}} are detectable.
    private static string ConcatenateBodyText(WordprocessingDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var part in AllTextParts(doc))
            foreach (var t in part.RootElement!.Descendants<Text>())
                sb.Append(t.Text);
        return sb.ToString();
    }

    private static SortedSet<string> ExtractPlaceholderNames(string text)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Match m in PlaceholderRegex.Matches(text))
            names.Add(m.Groups[1].Value);
        return names;
    }

    private static bool HaveSameRpr(Run r1, Run r2)
    {
        var x1 = r1.RunProperties?.OuterXml ?? "";
        var x2 = r2.RunProperties?.OuterXml ?? "";
        return string.Equals(x1, x2, StringComparison.Ordinal);
    }
}

/// <summary>Thrown when a required merge field is absent from the provided fields dictionary.</summary>
public sealed class TemplateValidationException(string message) : Exception(message);
