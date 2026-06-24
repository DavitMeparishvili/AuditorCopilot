namespace AuditorCopilot.Core.Models;

public class LlmUnreachableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// A retryable LLM failure (rate limit 429, overload 503/529, transient 5xx).
/// Subclasses <see cref="LlmUnreachableException"/> so that once backoff retries are
/// exhausted it still surfaces to the agent loop as an unreachable terminal state.
/// </summary>
public sealed class LlmTransientException(string message, int? retryAfterSeconds = null, Exception? inner = null)
    : LlmUnreachableException(message, inner)
{
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}

public class SqlGuardException(string message) : Exception(message);

/// <summary>
/// A configuration/setup error surfaced to the UI as actionable (not a 500). Phase 5: thrown by the
/// gateway resolver when a selected preset's provider has no resolvable key (§4.1/§4.6).
/// </summary>
public sealed class ConfigurationException(string message) : Exception(message);

public class ProposalValidationException(IReadOnlyList<ProposalValidationError> errors)
    : Exception($"Proposal validation failed: {errors.Count} error(s)")
{
    public IReadOnlyList<ProposalValidationError> Errors { get; } = errors;
}
