namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>Source type for a template binding (§4.1, D43).</summary>
public enum BindingSource { Unbound, Column, Const, Today, Ask }

/// <summary>
/// Binding for one template placeholder: maps a <c>{{Name}}</c> to a source of its value.
/// Immutable record — equality and hashing are structural.
/// </summary>
/// <param name="Name">Placeholder name, e.g. "AccountName".</param>
/// <param name="Source">Where the value comes from.</param>
/// <param name="Ref">Column name (Column) or config key (Const referencing config).</param>
/// <param name="Value">Literal value (Const with inline constant).</param>
/// <param name="OffsetDays">Days to add to today (Today bindings).</param>
/// <param name="Format">"currency", "date", or "raw" (null = raw).</param>
/// <param name="AskPrompt">Human-readable question shown when collecting Ask answers.</param>
public sealed record TemplateBinding(
    string Name,
    BindingSource Source,
    string? Ref = null,
    string? Value = null,
    int? OffsetDays = null,
    string? Format = null,
    string? AskPrompt = null);
