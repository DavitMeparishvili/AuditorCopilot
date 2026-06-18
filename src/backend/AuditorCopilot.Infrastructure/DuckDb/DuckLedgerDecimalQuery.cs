using AuditorCopilot.Core.Reconciliation;

namespace AuditorCopilot.Infrastructure.DuckDb;

/// <summary>
/// Infrastructure implementation of <see cref="ILedgerDecimalQuery"/> for the tie-out engine.
/// Runs a SqlGuard-validated, normalize_amount-enabled scalar query and returns a decimal
/// (0 when the aggregate is NULL — e.g. an empty file).
/// </summary>
public sealed class DuckLedgerDecimalQuery(DuckDbConnectionFactory factory, SqlGuard guard) : ILedgerDecimalQuery
{
    public Task<decimal> RunDecimalQueryAsync(string sql, CancellationToken ct)
    {
        var guarded = guard.Guard(sql);
        using var conn = factory.CreateRunConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = guarded;
        var result = cmd.ExecuteScalar();
        var value = result is null or DBNull ? 0m : Convert.ToDecimal(result);
        return Task.FromResult(value);
    }
}
