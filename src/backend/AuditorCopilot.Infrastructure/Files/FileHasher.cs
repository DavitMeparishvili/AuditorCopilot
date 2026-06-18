using System.Security.Cryptography;

namespace AuditorCopilot.Infrastructure.Files;

/// <summary>SHA-256 of file content, used for registry staleness detection (§4.1).</summary>
public static class FileHasher
{
    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
