using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public static class CrawlSitemapModel
{
    public static void ConfigureCrawlSitemaps(this ModelBuilder builder)
    {
        var sitemap = builder.Entity<CrawlSitemap>();
        sitemap.Property(x => x.Url).HasMaxLength(1000).IsRequired();
        sitemap.Property(x => x.UrlHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        sitemap.Property(x => x.DocumentSha256).HasMaxLength(64).IsUnicode(false);
        sitemap.HasIndex(x => new { x.RunId, x.UrlHash }).IsUnique();
        sitemap.HasIndex(x => new { x.RunId, x.Completed });
        sitemap.HasOne<CrawlRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
