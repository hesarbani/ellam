namespace Application;

// A queued automatic analysis carries only this non-secret snapshot, not page text
// or an API key. The persisted policy must be re-read at every network boundary.
public sealed record BusinessAiAutomationSnapshot(
    Guid SourceId, int SourceRevision, int PolicyRevision, string Provider, string Model,
    bool ExternalTransferAuthorized);

public sealed record BusinessAiAutomationState(
    Guid SourceId, int SourceRevision, int PolicyRevision, string Provider, string Model,
    bool SourceApproved, bool Enabled, bool ExternalTransferAuthorized);

public static class BusinessAiAutomationPolicy
{
    public static bool MayProcess(BusinessAiAutomationSnapshot snapshot, BusinessAiAutomationState current)
    {
        if (snapshot.SourceId == Guid.Empty || snapshot.SourceRevision < 1 || snapshot.PolicyRevision < 1 ||
            !current.Enabled || !current.SourceApproved || snapshot.SourceId != current.SourceId ||
            snapshot.SourceRevision != current.SourceRevision || snapshot.PolicyRevision != current.PolicyRevision ||
            string.IsNullOrWhiteSpace(snapshot.Model) || !string.Equals(snapshot.Model, current.Model, StringComparison.Ordinal) ||
            !string.Equals(snapshot.Provider, current.Provider, StringComparison.Ordinal)) return false;
        return snapshot.Provider switch
        {
            "Ollama" => true,
            "OpenAICompatible" => true,
            "OpenAI" => snapshot.ExternalTransferAuthorized && current.ExternalTransferAuthorized,
            _ => false
        };
    }
}
