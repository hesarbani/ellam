namespace Domain;
public enum SalesTaskStatus { Open, InProgress, Completed, Cancelled }
public sealed class SalesTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Assignee { get; set; } = string.Empty;
    public Guid? OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }
    public DateOnly? DueOn { get; set; }
    public SalesTaskStatus Status { get; set; } = SalesTaskStatus.Open;
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
