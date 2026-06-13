using AuditorCopilot.Core.Models;

namespace AuditorCopilot.Core.Agent;

public interface IProposalValidator
{
    (IReadOnlyList<Proposal> Proposals, IReadOnlyList<ProposalValidationError> Errors) Validate(
        string runId,
        string emitProposalsArgumentsJson,
        SelectionSchema selectionSchema,
        IReadOnlyList<ToolCallTrace> runTrace);
}
