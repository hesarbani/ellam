using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;
public static class CrawlModel
{
    public static void ConfigureCrawling(this ModelBuilder builder)
    {
        builder.Entity<CrawlRun>().Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Entity<CrawlRun>().Property(x => x.StopReason).HasMaxLength(100);
        builder.Entity<CrawlRun>().HasIndex(x => new { x.SourceId, x.CreatedAt });
        builder.Entity<CrawlRun>().HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<CrawlPage>().Property(x => x.Url).HasMaxLength(1000).IsRequired();
        builder.Entity<CrawlPage>().Property(x => x.UrlHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Entity<CrawlPage>().HasIndex(x => new { x.RunId, x.UrlHash }).IsUnique();
        builder.Entity<CrawlPage>().HasOne<CrawlRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<CrawlPage>().HasOne<SourceCategory>().WithMany().HasForeignKey(x => x.SourceCategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
