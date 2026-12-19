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
        var campaign = await db.Campaigns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == recipient.CampaignId, cancellationToken);
        var settings = await CampaignDelivery.Settings(db,cancellationToken);
        if (!settings.SandboxCampaignsEnabled)
            return await RejectAsync(recipient,"SANDBOX_DISABLED",cancellationToken);
        if (campaign == null || campaign.Revision != recipient.CampaignRevision || recipient.Purpose != campaign.Purpose ||
            lease.IdempotencyKey != recipient.IdempotencyKey || recipient.ChannelAddress != "sandbox:"+recipient.ContactId.ToString("N") ||
            !await CampaignDelivery.Reviewed(db,campaign,settings,cancellationToken))
            return await RejectAsync(recipient,"CAMPAIGN_REVISION",cancellationToken);
        if (!CampaignDelivery.Within(campaign,settings,DateTimeOffset.UtcNow))
            return await RejectAsync(recipient,"OUTSIDE_WINDOW",cancellationToken);
        if (!await (await CampaignDelivery.Members(db,campaign,cancellationToken)).AnyAsync(x=>x.Id==recipient.ContactId,cancellationToken))
            return await RejectAsync(recipient,"OUTSIDE_SEGMENT",cancellationToken);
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
