using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public static class WebsiteProfileModel
{
    public static void ConfigureWebsiteProfiles(this ModelBuilder builder)
    {
        var profile = builder.Entity<WebsiteProfileVersion>();
        profile.Property(x => x.RulesJson).HasMaxLength(32000).IsRequired();
        profile.Property(x => x.CreatedBy).HasMaxLength(450).IsRequired();
        profile.Property(x => x.ApprovedBy).HasMaxLength(450);
        profile.HasIndex(x => new { x.SourceId, x.Version }).IsUnique();
        profile.Property(x => x.ScopeKey).HasMaxLength(64).HasDefaultValue("legacy");
        profile.HasIndex(x => new { x.SourceId, x.ScopeKey }).IsUnique().HasFilter("[IsActive] = 1");
        profile.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
    }
}
