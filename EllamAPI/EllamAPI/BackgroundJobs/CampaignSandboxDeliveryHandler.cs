using System.Text.Json;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public sealed class CampaignSandboxDeliveryHandler(
    EllamDbContext db,
    IContactConsentEvaluator consent,
    IDeliveryProvider provider,
    ILogger<CampaignSandboxDeliveryHandler> logger) : IJobHandler
{
    public const string Kind = "campaign-sandbox-delivery";

    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(lease.Payload, out var recipientId)) return new(JobFailure.Permanent, "INVALID_RECIPIENT");
        var recipient = await db.CampaignRecipients.SingleOrDefaultAsync(x => x.Id == recipientId, cancellationToken);
        if (recipient is null) return new(JobFailure.Permanent, "RECIPIENT_MISSING");
        if (recipient.Status == "SandboxAccepted") return JobResult.Success();
        if (recipient.Status != "Queued") return new(JobFailure.Permanent, "RECIPIENT_STATE");
        var campaign = await db.Campaigns.SingleOrDefaultAsync(x => x.Id == recipient.CampaignId, cancellationToken);
        if (campaign is null || campaign.Revision != recipient.CampaignRevision || campaign.Status != CampaignStatus.Review || campaign.MessageContent.Length == 0 || campaign.ProviderMode != "sandbox" || campaign.DeliveryChannel != PermissionChannel.Sms)
            return await RejectAsync(recipient, "CAMPAIGN_REVISION", cancellationToken);
        var product = campaign.ProductId is { } productId ? await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == productId, cancellationToken) : null;
        if (product is null || product.Status != ProductStatus.Active || product.UpdatedAt != campaign.ProductUpdatedAt)
            return await RejectAsync(recipient, "PRODUCT_CHANGED", cancellationToken);
        var decision = await consent.Evaluate(recipient.ContactId, PermissionChannel.Sms, recipient.Purpose, cancellationToken);
        if (decision != ConsentEvaluation.Allowed) return await RejectAsync(recipient, "CONSENT_BLOCKED", cancellationToken);

        var result = await provider.SubmitAsync(new DeliveryRequest(recipient.IdempotencyKey, recipient.ChannelAddress, campaign.MessageContent, "Sms"), cancellationToken);
        switch (result.Outcome)
        {
            case DeliveryOutcome.Accepted:
                recipient.Status = "SandboxAccepted";
                recipient.ProviderReference = result.ProviderReference;
                recipient.SubmittedAt = DateTimeOffset.UtcNow;
                db.CampaignRecipientEvents.Add(new CampaignRecipientEvent { RecipientId = recipient.Id, Action = "SandboxAccepted", ProviderReference = result.ProviderReference });
                await db.SaveChangesAsync(cancellationToken);
                return JobResult.Success();
            case DeliveryOutcome.RejectedPermanent:
                return await RejectAsync(recipient, "SANDBOX_REJECTED", cancellationToken);
            case DeliveryOutcome.RetryableBeforeSubmission:
                return new(JobFailure.Retryable, "SANDBOX_TEMPORARY");
            default:
                logger.LogError("Sandbox provider returned an unknown outcome");
                recipient.Status = "NeedsReview";
                recipient.ErrorCode = "UNKNOWN_OUTCOME";
                db.CampaignRecipientEvents.Add(new CampaignRecipientEvent { RecipientId = recipient.Id, Action = "NeedsReview", ErrorCode = recipient.ErrorCode });
                await db.SaveChangesAsync(cancellationToken);
                return new(JobFailure.UnknownOutcome, "UNKNOWN_OUTCOME");
        }
    }

    private async Task<JobResult> RejectAsync(CampaignRecipient recipient, string code, CancellationToken ct)
    {
        recipient.Status = "Blocked";
        recipient.ErrorCode = code;
        db.CampaignRecipientEvents.Add(new CampaignRecipientEvent { RecipientId = recipient.Id, Action = "Blocked", ErrorCode = code });
        await db.SaveChangesAsync(ct);
        return new(JobFailure.Permanent, code);
    }
}
