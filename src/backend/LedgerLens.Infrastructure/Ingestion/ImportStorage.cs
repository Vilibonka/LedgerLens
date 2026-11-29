using LedgerLens.Domain;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Ingestion;

public sealed class ImportPreview
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid OwnerId { get; init; }
    public required string Source { get; init; }
    public required ImportFormat Format { get; init; }
    public required string Sha256 { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public byte[]? Content { get; set; }
    public Guid? BatchId { get; set; }
    public int Inserted { get; set; }
    public int Duplicates { get; set; }
    public bool IdenticalFile { get; set; }
}

public sealed class ImportedFile
{
    public required Guid ImportBatchId { get; init; }
    public required ImportFormat Format { get; init; }
    public required byte[] Content { get; init; }
    public required int Inserted { get; init; }
    public required int Duplicates { get; init; }
}

public static class ImportStorage
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<ImportPreview>(entity =>
        {
            entity.ToTable("ImportPreviews", table =>
            {
                table.HasCheckConstraint("CK_Preview_Payload",
                    """("BatchId" IS NULL AND octet_length("Content") BETWEEN 1 AND 5242880 AND "Content" IS NOT NULL) OR ("BatchId" IS NOT NULL AND "Content" IS NULL)""");
                table.HasCheckConstraint("CK_Preview_Format", "\"Format\" IN (1, 2, 3)");
            });
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.Sha256).HasMaxLength(64);
            entity.HasIndex(value => new { value.OrganizationId, value.OwnerId, value.ExpiresAt });
            entity.HasIndex(value => value.ExpiresAt).HasFilter("\"BatchId\" IS NULL");
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ImportBatch>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BatchId, value.Source })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Source }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ImportedFile>(entity =>
        {
            entity.ToTable("ImportedFiles", table =>
            {
                table.HasCheckConstraint("CK_ImportedFile_Size", """octet_length("Content") BETWEEN 1 AND 5242880""");
                table.HasCheckConstraint("CK_ImportedFile_Format", "\"Format\" IN (1, 2, 3)");
            });
            entity.HasKey(value => value.ImportBatchId);
            entity.Property(value => value.ImportBatchId).ValueGeneratedNever();
            entity.HasOne<ImportBatch>().WithOne().HasForeignKey<ImportedFile>(value => value.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    public static IQueryable<ImportPreview> ExpiredPreviews(this LedgerLensDbContext db, DateTimeOffset now) =>
        db.ImportPreviews.Where(value => value.BatchId == null && value.ExpiresAt <= now);
}
