using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public static class BusinessAiAutomationModel
{
    public static void ConfigureBusinessAiAutomation(this ModelBuilder builder)
    {
        var policy = builder.Entity<BusinessAiAutomationSetting>();
        policy.HasKey(x => x.SourceId);
        policy.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        policy.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        policy.Property(x => x.Model).HasMaxLength(128).IsRequired();
        policy.Property(x => x.UpdatedBy).HasMaxLength(450).IsRequired();
        policy.Property(x => x.Revision).IsConcurrencyToken();
        var events = builder.Entity<BusinessAiAutomationEvent>();
        events.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        events.HasIndex(x => new { x.SourceId, x.Revision }).IsUnique();
        events.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        events.Property(x => x.Model).HasMaxLength(128).IsRequired();
        events.Property(x => x.ActorId).HasMaxLength(450).IsRequired();
        var suggestion = builder.Entity<BusinessAiSuggestion>();
        suggestion.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        suggestion.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        suggestion.HasOne<QueuedJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        suggestion.HasIndex(x => new { x.JobId, x.Key }).IsUnique();
        suggestion.HasIndex(x => new { x.OrganizationId, x.ObservedAt });
        suggestion.Property(x => x.Key).HasMaxLength(40).IsRequired();
        suggestion.Property(x => x.Value).HasMaxLength(1000).IsRequired();
        suggestion.Property(x => x.Evidence).HasMaxLength(2000).IsRequired();
        suggestion.Property(x => x.SourceUrl).HasMaxLength(1000).IsRequired();
        suggestion.Property(x => x.ContentHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        suggestion.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        suggestion.Property(x => x.Model).HasMaxLength(128).IsRequired();
    }
}
