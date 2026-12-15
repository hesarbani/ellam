namespace Domain;
public enum OpportunityStage { Identified, Qualified, Proposal, Negotiation, Won, Lost }
public sealed class Opportunity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ProductId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public string AssignedTo { get; set; } = string.Empty;
    public decimal? ExpectedValue { get; set; }
    public string LostReason { get; set; } = string.Empty;
    public OpportunityStage Stage { get; set; } = OpportunityStage.Identified;
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
