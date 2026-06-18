namespace AuditorCopilot.Core.Tests;

/// <summary>Locates the repo's tests/fixtures directory from the test output dir.</summary>
public static class TestFixtures
{
    public static string Root
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null)
            {
                var candidate = Path.Combine(dir, "tests", "fixtures");
                if (Directory.Exists(candidate)) return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            throw new DirectoryNotFoundException("Cannot find tests/fixtures from " + AppContext.BaseDirectory);
        }
    }

    public static string Golden(params string[] parts) =>
        Path.Combine(new[] { Root, "golden" }.Concat(parts).ToArray());

    /// <summary>Splits a CSV line on the FIRST comma; strips surrounding double-quotes from the value.</summary>
    public static (string Key, string Value) SplitFirstComma(string line)
    {
        var i = line.IndexOf(',');
        var key = line[..i];
        var val = line[(i + 1)..];
        if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
            val = val[1..^1];
        return (key, val);
    }
}
