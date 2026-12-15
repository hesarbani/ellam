using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public static class SiteStructureAnalysisModel
{
    public static void ConfigureSiteStructureAnalysis(this ModelBuilder builder)
    {
        var policy = builder.Entity<SiteStructurePolicy>(); policy.HasKey(x => x.SourceId);
        policy.Property(x => x.Provider).HasMaxLength(32); policy.Property(x => x.Model).HasMaxLength(128); policy.Property(x => x.UpdatedBy).HasMaxLength(450);
        policy.HasOne<DiscoverySource>().WithOne().HasForeignKey<SiteStructurePolicy>(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        var proposal = builder.Entity<SiteStructureProposal>(); proposal.HasKey(x => x.JobId);
        proposal.Property(x => x.SourceUrl).HasMaxLength(1000); proposal.Property(x => x.EvidenceJson).HasMaxLength(24000); proposal.Property(x => x.SampleHash).HasMaxLength(64); proposal.Property(x => x.Provider).HasMaxLength(32); proposal.Property(x => x.Model).HasMaxLength(128);
        proposal.Property(x => x.PageType).HasMaxLength(32); proposal.Property(x => x.ValidationCode).HasMaxLength(64);
        proposal.HasIndex(x => new { x.SourceId, x.CreatedAt });
        proposal.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasOne<WebsiteProfileVersion>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Restrict);
    }
}
