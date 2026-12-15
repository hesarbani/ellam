using Domain;

namespace Application;

public enum ConsentEvaluation { Allowed, InvalidRequest, ContactMissing, Suppressed, NoConsent, Revoked, Ambiguous }

// A point-in-time observation, not a reservation or authorization to send.
public interface IContactConsentEvaluator
{
    Task<ConsentEvaluation> Evaluate(Guid contactId, PermissionChannel channel, string? purpose, CancellationToken ct);
}
