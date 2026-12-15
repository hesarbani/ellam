using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public static class SourcePageIndexModel
{
    public static void ConfigureSourcePageIndex(this ModelBuilder builder)
    {
        var page = builder.Entity<IndexedSourcePage>();
        page.Property(x => x.Url).HasMaxLength(1000).IsRequired();
        page.Property(x => x.UrlHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        page.Property(x => x.Title).HasMaxLength(500);
        page.Property(x => x.PageType).HasMaxLength(100);
        page.Property(x => x.ContentType).HasMaxLength(150);
        page.HasIndex(x => new { x.SourceId, x.UrlHash }).IsUnique();
        page.HasIndex(x => new { x.SourceId, x.LastObservedAt, x.Id });
        page.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        page.HasOne<CrawlRun>().WithMany().HasForeignKey(x => x.LastRunId).OnDelete(DeleteBehavior.Restrict);
    }
}
