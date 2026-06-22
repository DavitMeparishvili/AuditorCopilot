using System.Text.Json;
using System.Text.Json.Nodes;

namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>
/// Optional data-source binding: which registered file + filter to query for row data (D48).
/// When set, the resolver fetches rows itself via DuckDB; when absent the agent supplies them.
/// </summary>
public sealed record DataSourceBinding(
    string FileId,
    string? Filter = null);

/// <summary>
/// Complete binding set for one template: ordered list of field bindings + optional data-source.
/// Serialises to/from the <c>schema_json</c> column (D41).
///
/// Two on-disk shapes:
/// <list type="bullet">
///   <item><b>v2 (object)</b>: <c>{"schemaVersion":2, "fields":[…], "dataSource":{…}}</c> — this class.</item>
///   <item><b>Legacy (array)</b>: plain <c>["Name",…]</c> or <c>[{"Name":…,"DuckDbType":"placeholder"}]</c>
///         — parsed as all-Unbound for back-compat.</item>
/// </list>
/// </summary>
public sealed class TemplateBindingSet
{
    public IReadOnlyList<TemplateBinding> Fields { get; }
    public DataSourceBinding? DataSource { get; }

    public TemplateBindingSet(IReadOnlyList<TemplateBinding> fields, DataSourceBinding? dataSource = null)
    {
        Fields = fields;
        DataSource = dataSource;
    }

    /// <summary>True if at least one field has a non-Unbound source.</summary>
    public bool HasAnyBound => Fields.Any(f => f.Source != BindingSource.Unbound);

    /// <summary>True if every field has a non-Unbound source.</summary>
    public bool AllBound => Fields.Count > 0 && Fields.All(f => f.Source != BindingSource.Unbound);

    // ── Parsing ──────────────────────────────────────────────────────────────────

    public static TemplateBindingSet Parse(string? schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
            return new TemplateBindingSet([]);

        try
        {
            using var doc = JsonDocument.Parse(schemaJson);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("schemaVersion", out var v) && v.TryGetInt32(out var ver) && ver == 2)
                    return ParseV2(root);
                return new TemplateBindingSet([]);
            }

            if (root.ValueKind == JsonValueKind.Array)
                return ParseLegacyArray(root);
        }
        catch (JsonException) { }
        return new TemplateBindingSet([]);
    }

    static TemplateBindingSet ParseV2(JsonElement root)
    {
        var fields = new List<TemplateBinding>();
        if (root.TryGetProperty("fields", out var fieldsElem) && fieldsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in fieldsElem.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                var sourceStr = item.TryGetProperty("source", out var s) ? s.GetString() ?? "unbound" : "unbound";
                var source = ParseSource(sourceStr);

                string? bindingRef = item.TryGetProperty("ref", out var r) ? r.GetString() : null;
                string? bindingValue = item.TryGetProperty("value", out var val) ? val.GetString() : null;
                int? offsetDays = null;
                if (item.TryGetProperty("offsetDays", out var od) && od.ValueKind == JsonValueKind.Number)
                    offsetDays = od.GetInt32();
                string? format = item.TryGetProperty("format", out var fmt) ? fmt.GetString() : null;
                string? askPrompt = item.TryGetProperty("askPrompt", out var ap) ? ap.GetString() : null;

                fields.Add(new TemplateBinding(name, source, bindingRef, bindingValue, offsetDays, format, askPrompt));
            }
        }

        DataSourceBinding? dataSource = null;
        if (root.TryGetProperty("dataSource", out var ds) && ds.ValueKind == JsonValueKind.Object)
        {
            var fileId = ds.TryGetProperty("fileId", out var fid) ? fid.GetString() ?? "" : "";
            var filter = ds.TryGetProperty("filter", out var flt) ? flt.GetString() : null;
            if (!string.IsNullOrWhiteSpace(fileId))
                dataSource = new DataSourceBinding(fileId, filter);
        }

        return new TemplateBindingSet(fields, dataSource);
    }

    static TemplateBindingSet ParseLegacyArray(JsonElement root)
    {
        var fields = new List<TemplateBinding>();
        foreach (var item in root.EnumerateArray())
        {
            string? name = null;
            if (item.ValueKind == JsonValueKind.String)
            {
                name = item.GetString();
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                // Legacy SchemaColumn: {"Name":"...","DuckDbType":"placeholder"} or camelCase {"name":...}
                if (item.TryGetProperty("Name", out var n)) name = n.GetString();
                else if (item.TryGetProperty("name", out var nc)) name = nc.GetString();
            }
            if (!string.IsNullOrWhiteSpace(name))
                fields.Add(new TemplateBinding(name, BindingSource.Unbound));
        }
        return new TemplateBindingSet(fields);
    }

    static BindingSource ParseSource(string s) => s.ToLowerInvariant() switch
    {
        "column" => BindingSource.Column,
        "const"  => BindingSource.Const,
        "today"  => BindingSource.Today,
        "ask"    => BindingSource.Ask,
        _        => BindingSource.Unbound,
    };

    // ── Serialisation ─────────────────────────────────────────────────────────────

    public string Serialize()
    {
        var root = new JsonObject { ["schemaVersion"] = 2 };

        var fieldsArr = new JsonArray();
        foreach (var f in Fields)
        {
            var item = new JsonObject
            {
                ["name"]   = f.Name,
                ["source"] = f.Source.ToString().ToLowerInvariant(),
            };
            if (f.Ref != null)         item["ref"]       = f.Ref;
            if (f.Value != null)       item["value"]     = f.Value;
            if (f.OffsetDays.HasValue) item["offsetDays"] = f.OffsetDays.Value;
            if (f.Format != null)      item["format"]    = f.Format;
            if (f.AskPrompt != null)   item["askPrompt"] = f.AskPrompt;
            fieldsArr.Add(item);
        }
        root["fields"] = fieldsArr;

        if (DataSource != null)
        {
            var ds = new JsonObject { ["fileId"] = DataSource.FileId };
            if (DataSource.Filter != null) ds["filter"] = DataSource.Filter;
            root["dataSource"] = ds;
        }

        return root.ToJsonString();
    }

    // ── Display helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Returns a compact inline representation for the agent prompt, e.g.
    /// "AccountName←col:account_name, Balance←col:balance($), AuditFirmName←const, …"
    /// </summary>
    public string ToPromptSummary()
    {
        if (Fields.Count == 0) return "(no fields)";
        return string.Join(", ", Fields.Select(FieldTag));
    }

    static string FieldTag(TemplateBinding f) => f.Source switch
    {
        BindingSource.Column => $"{f.Name}←col:{f.Ref ?? f.Name}{FormatTag(f.Format)}",
        BindingSource.Const  => $"{f.Name}←const",
        BindingSource.Today  => f.OffsetDays is > 0
            ? $"{f.Name}←today+{f.OffsetDays}"
            : f.OffsetDays is < 0
                ? $"{f.Name}←today{f.OffsetDays}"
                : $"{f.Name}←today",
        BindingSource.Ask    => $"{f.Name}←ASK",
        _                    => $"{f.Name}←UNBOUND",
    };

    static string FormatTag(string? format) => format?.ToLowerInvariant() switch
    {
        "currency" => "($)",
        "date"     => "(date)",
        _          => "",
    };
}
