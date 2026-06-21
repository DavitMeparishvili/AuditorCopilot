namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>Row model for the <c>generated_documents</c> table (§4.5).</summary>
public sealed class GeneratedDocument
{
    public string Id              { get; set; } = "";
    public string RunId           { get; set; } = "";
    public int    Seq             { get; set; }
    public string AccountName     { get; set; } = "";
    public string Balance         { get; set; } = "";
    public string? TemplateFileId { get; set; }
    public string TemplateHash    { get; set; } = "";
    public string OutputPath      { get; set; } = "";
    public string FileHash        { get; set; } = "";
    public string GeneratedAt     { get; set; } = "";
    public string? MergeFieldsJson { get; set; }
}
