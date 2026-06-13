namespace AuditorCopilot.Core.Models;

public class LlmUnreachableException(string message, Exception? inner = null)
    : Exception(message, inner);

public class SqlGuardException(string message) : Exception(message);

public class ProposalValidationException(IReadOnlyList<ProposalValidationError> errors)
    : Exception($"Proposal validation failed: {errors.Count} error(s)")
{
    public IReadOnlyList<ProposalValidationError> Errors { get; } = errors;
}
