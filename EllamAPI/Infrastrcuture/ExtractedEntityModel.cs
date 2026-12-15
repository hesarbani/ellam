using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public static class ExtractedEntityModel
{
    public static void ConfigureExtractedEntities(this ModelBuilder builder)
    {
        var entity = builder.Entity<ExtractedEntity>();
        entity.Property(x => x.SourceUrl).HasMaxLength(1000).IsRequired();
        entity.Property(x => x.SourceUrlHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        entity.Property(x => x.EntityType).HasMaxLength(64).IsUnicode(false).UseCollation("Latin1_General_100_BIN2").IsRequired();
        entity.Property(x => x.SourceEntityKey).HasMaxLength(500).IsRequired();
        entity.Property(x => x.SourceEntityKeyHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        entity.HasIndex(x => new { x.SourceId, x.SourceUrlHash, x.EntityType, x.SourceEntityKeyHash }).IsUnique();
        entity.HasIndex(x => new { x.SourceId, x.LastObservedAt, x.Id });
        entity.HasOne<DiscoverySource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        var field = builder.Entity<ExtractedFieldObservation>();
        field.Property(x => x.FieldName).HasMaxLength(64).IsUnicode(false).UseCollation("Latin1_General_100_BIN2").IsRequired();
        field.Property(x => x.ValueHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        field.Property(x => x.RawValue).HasMaxLength(2000).IsRequired();
        field.Property(x => x.NormalizedValue).HasMaxLength(2000);
        field.Property(x => x.Evidence).HasMaxLength(4000).IsRequired();
        field.Property(x => x.Method).HasMaxLength(50).IsRequired();
        field.Property(x => x.Confidence).HasPrecision(4, 3);
        field.Property(x => x.ReviewStatus).HasMaxLength(20).IsRequired();
        field.Property(x => x.ReviewedBy).HasMaxLength(450);
        field.Property(x => x.Revision).IsConcurrencyToken();
        field.HasIndex(x => new { x.EntityId, x.FieldName, x.ValueHash }).IsUnique();
        field.HasIndex(x => new { x.EntityId, x.ObservedAt, x.Id });
        field.HasOne<ExtractedEntity>().WithMany().HasForeignKey(x => x.EntityId).OnDelete(DeleteBehavior.Restrict);
        var review = builder.Entity<ExtractedFieldReviewEvent>();
        review.Property(x => x.Decision).HasMaxLength(20).IsRequired();
        review.Property(x => x.ActorId).HasMaxLength(450).IsRequired();
        review.HasIndex(x => new { x.ObservationId, x.Revision }).IsUnique();
        review.HasOne<ExtractedFieldObservation>().WithMany().HasForeignKey(x => x.ObservationId).OnDelete(DeleteBehavior.Restrict);
    }
}
