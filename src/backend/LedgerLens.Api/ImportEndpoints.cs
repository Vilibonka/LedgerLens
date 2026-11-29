using System.Security.Cryptography;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Marketplace;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class ImportEndpoints
{
    private const int ActivePreviewLimit = 10;

    public static void MapImports(this RouteGroupBuilder organization)
    {
        var imports = organization.MapGroup("/imports").WithTags("Imports");
        imports.MapPost("/previews", UploadAsync).RequireOrganization(OrganizationRole.FinanceAnalyst).RequireRateLimiting("imports");
        imports.MapGet("/previews/{previewId:guid}", GetPreviewAsync).RequireOrganization(OrganizationRole.FinanceAnalyst);
        imports.MapPost("/previews/{previewId:guid}/confirm", ConfirmAsync).RequireOrganization(OrganizationRole.FinanceAnalyst);
        var readers = new[] { OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor };
        imports.MapGet("/", HistoryAsync).RequireOrganization(readers);
        imports.MapGet("/{batchId:guid}/original", OriginalAsync).RequireOrganization(readers);
    }

    private static async Task<IResult> UploadAsync(Guid organizationId, string format, string? source, HttpContext context,
        LedgerLensDbContext db, ImportAnalyzer analyzer, TimeProvider clock, CancellationToken ct)
    {
        var selectedFormat = format switch
        {
            "ubl-tr-xml" => ImportFormat.UblTrXml,
            "bank-csv-v1" => ImportFormat.BankCsvV1,
            ImportFormats.MarketplaceSource => ImportFormat.MarketplaceCsvV1,
            _ => (ImportFormat?)null
        };
        var contentType = context.Request.ContentType?.Split(';', 2)[0].Trim().ToLowerInvariant();
        if (selectedFormat is null || (selectedFormat == ImportFormat.UblTrXml
            ? !(contentType is "application/xml" or "text/xml")
            : contentType != "text/csv"))
            return Results.Problem(title: "Select a supported file format and content type.", statusCode: 415);

        if (selectedFormat == ImportFormat.UblTrXml)
            source = ImportFormats.InvoiceSource;
        else if (selectedFormat == ImportFormat.MarketplaceCsvV1)
            source = ImportFormats.MarketplaceSource;
        else if (source is null || !OrganizationAdministration.IsKey(source, 64))
            return Results.Problem(title: "Select the registered bank source.", statusCode: 400);

        if (context.Request.ContentLength > ImportFormats.MaxBytes)
            return TooLarge();

        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false })
            limit.MaxRequestBodySize = ImportFormats.MaxBytes + 1L;

        byte[] content;
        try
        {
            using var storage = new MemoryStream();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var length = (int)Math.Min(buffer.Length, ImportFormats.MaxBytes + 1L - storage.Length);
                var read = await context.Request.Body.ReadAsync(buffer.AsMemory(0, length), ct);
                if (read == 0)
                    break;
                if (storage.Length + read > ImportFormats.MaxBytes)
                    return TooLarge();
                storage.Write(buffer.AsSpan(0, read));
            }
            content = storage.ToArray();
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }

        var digest = Convert.ToHexStringLower(SHA256.HashData(content));
        var parsed = ImportFormats.Parse(selectedFormat.Value, content, ct);
        var analysis = await analyzer.AnalyzeAsync(parsed, organizationId, source, digest, ct);
        var report = analysis.Report(digest);
        if (!report.CanConfirm && analysis.IdentityConflicts.Count == 0 && analysis.MarketplaceConflicts.Count == 0)
            return Results.Ok(report);

        var actor = Actor(context);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OrganizationAccess.LockAsync(db, organizationId, ct);
        if (await MembershipFailureAsync(db, organizationId, actor, ct) is { } failure)
            return failure;

        var now = clock.GetUtcNow();
        if (!report.CanConfirm)
        {
            await SaveConflictEvidenceAsync(db, organizationId, actor, context.TraceIdentifier, digest, analysis, now, ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(report);
        }

        await db.ExpiredPreviews(now).Where(value => value.OrganizationId == organizationId && value.OwnerId == actor)
            .ExecuteDeleteAsync(ct);
        var active = await db.ImportPreviews.CountAsync(value => value.OrganizationId == organizationId
            && value.OwnerId == actor && value.BatchId == null, ct);
        if (active >= ActivePreviewLimit)
            return Results.Problem(title: "The active preview limit has been reached. Confirm a preview or wait for expiry.", statusCode: 429);

        var preview = new ImportPreview
        {
            OrganizationId = organizationId, OwnerId = actor, Source = source, Format = selectedFormat.Value,
            Sha256 = digest, ExpiresAt = now.AddHours(24), Content = content
        };
        db.ImportPreviews.Add(preview);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(report with { PreviewId = preview.Id, ExpiresAt = preview.ExpiresAt });
    }

    private static async Task<IResult> GetPreviewAsync(Guid organizationId, Guid previewId, HttpContext context,
        LedgerLensDbContext db, ImportAnalyzer analyzer, TimeProvider clock, CancellationToken ct)
    {
        var actor = Actor(context);
        var preview = await db.ImportPreviews.AsNoTracking().SingleOrDefaultAsync(value => value.Id == previewId
            && value.OrganizationId == organizationId && value.OwnerId == actor, ct);
        if (preview is null)
            return Results.NotFound();
        if (preview.BatchId is { } batchId)
            return Results.Ok(Receipt(preview, batchId));
        if (preview.ExpiresAt <= clock.GetUtcNow())
            return Expired();

        var parsed = ImportFormats.Parse(preview.Format, preview.Content!, ct);
        var analysis = await analyzer.AnalyzeAsync(parsed, organizationId, preview.Source, preview.Sha256, ct);
        return Results.Ok(analysis.Report(preview.Sha256, preview.Id, preview.ExpiresAt));
    }

    private static async Task<IResult> ConfirmAsync(Guid organizationId, Guid previewId, HttpContext context,
        LedgerLensDbContext db, ImportAnalyzer analyzer, TimeProvider clock, CancellationToken ct)
    {
        var actor = Actor(context);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OrganizationAccess.LockAsync(db, organizationId, ct);
        if (await MembershipFailureAsync(db, organizationId, actor, ct) is { } failure)
            return failure;

        var matches = await db.ImportPreviews.FromSqlInterpolated($"""
            SELECT * FROM "ImportPreviews"
            WHERE "OrganizationId" = {organizationId} AND "OwnerId" = {actor} AND "Id" = {previewId}
            FOR UPDATE
            """).ToListAsync(ct);
        var preview = matches.SingleOrDefault();
        if (preview is null)
            return Results.NotFound();
        if (preview.BatchId is { } completedBatch)
            return Results.Ok(Receipt(preview, completedBatch));

        var now = clock.GetUtcNow();
        if (preview.ExpiresAt <= now)
            return Expired();

        var parsed = ImportFormats.Parse(preview.Format, preview.Content!, ct);
        var analysis = await analyzer.AnalyzeAsync(parsed, organizationId, preview.Source, preview.Sha256, ct);
        var report = analysis.Report(preview.Sha256, preview.Id, preview.ExpiresAt);
        if (!report.CanConfirm)
        {
            await SaveConflictEvidenceAsync(db, organizationId, actor, context.TraceIdentifier, preview.Sha256, analysis, now, ct);
            await transaction.CommitAsync(ct);
            return Results.Conflict(report);
        }

        var batchId = analysis.ExistingBatchId ?? PersistBatch(db, preview, analysis, report, now);
        preview.BatchId = batchId;
        preview.Content = null;
        preview.Inserted = report.Accepted;
        preview.Duplicates = report.Duplicates;
        preview.IdenticalFile = report.IdenticalFile;
        db.AuditEvents.Add(new()
        {
            ActorId = actor, OrganizationId = organizationId, ResourceId = batchId, CorrelationId = context.TraceIdentifier,
            Action = report.IdenticalFile ? "import.reused" : "import.confirmed", OccurredAt = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            if (report.Accepted > 0)
                await FinancialRevision.AdvanceAsync(db, organizationId, ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
        {
            return Results.Problem(title: "The source data changed during confirmation. Review the preview again.", statusCode: 409);
        }
        catch (PostgresException error) when (error is
            { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: "MarketplaceRefundCapacity" })
        {
            return Results.Problem(title: "Marketplace evidence conflicts with the confirmed records.", statusCode: 409);
        }
        return Results.Ok(Receipt(preview, batchId));
    }

    private static async Task SaveConflictEvidenceAsync(LedgerLensDbContext db, Guid organizationId, Guid actor,
        string correlationId, string digest, ImportAnalysis analysis, DateTimeOffset now, CancellationToken ct)
    {
        var added = analysis.IdentityConflicts.Count > 0 && await RejectedImportEvidence.RecordAsync(db, organizationId, digest, analysis.IdentityConflicts, now, ct);
        if (analysis.MarketplaceConflicts.Count > 0)
        {
            var known = await db.AuditEvents.Where(value => value.OrganizationId == organizationId
                && value.Action == "marketplace.import-conflict" && value.ResourceId.HasValue
                && analysis.MarketplaceConflicts.Contains(value.ResourceId.Value))
                .Select(value => value.ResourceId!.Value).ToArrayAsync(ct);
            foreach (var id in analysis.MarketplaceConflicts.Except(known))
            {
                db.AuditEvents.Add(new()
                {
                    OrganizationId = organizationId, ActorId = actor, ResourceId = id,
                    CorrelationId = correlationId, Action = "marketplace.import-conflict", OccurredAt = now
                });
                added = true;
            }
        }
        if (!added)
            return;

        foreach (var record in db.ChangeTracker.Entries<RejectedImportEvidence>().Where(value => value.State == EntityState.Added).ToArray())
            db.AuditEvents.Add(new()
            {
                OrganizationId = organizationId, ActorId = actor, ResourceId = record.Entity.Id,
                CorrelationId = correlationId, Action = "import.conflict-observed", OccurredAt = now
            });
        await db.SaveChangesAsync(ct);
        await FinancialRevision.AdvanceAsync(db, organizationId, ct);
    }

    private static Guid PersistBatch(LedgerLensDbContext db, ImportPreview preview, ImportAnalysis analysis,
        ImportReport report, DateTimeOffset now)
    {
        var batch = new ImportBatch
        {
            OrganizationId = preview.OrganizationId, Source = preview.Source, Sha256 = preview.Sha256,
            ParserVersion = ImportFormats.Version(preview.Format), RecordedAt = now
        };
        db.ImportBatches.Add(batch);
        db.ImportedFiles.Add(new()
        {
            ImportBatchId = batch.Id, Format = preview.Format, Content = preview.Content!,
            Inserted = report.Accepted, Duplicates = report.Duplicates
        });

        if (analysis.InvoiceToInsert is { } data)
        {
            var invoice = new Invoice
            {
                OrganizationId = batch.OrganizationId, ImportBatchId = batch.Id, Source = batch.Source,
                IssuerKey = data.Issuer, BuyerKey = data.Buyer, InvoiceNumber = data.Number, SourceUuid = data.Uuid,
                IssueDate = data.IssueDate, DueDate = data.DueDate, PayableMinor = data.Minor, OriginalAmount = data.OriginalAmount,
                SourceLocation = "/Invoice[1]"
            };
            db.Invoices.Add(invoice);
            db.InvoiceLines.AddRange(data.Lines.Select((line, index) => new InvoiceLine
            {
                OrganizationId = batch.OrganizationId, InvoiceId = invoice.Id, ExternalKey = line.Key, AmountMinor = line.Minor,
                OriginalAmount = line.OriginalAmount, SourceLocation = $"/Invoice[1]/InvoiceLine[{index + 1}]"
            }));
        }

        db.BankTransactions.AddRange(analysis.TransactionsToInsert.Select(item => new BankTransaction
        {
            OrganizationId = batch.OrganizationId, ImportBatchId = batch.Id, Source = batch.Source, BankAccountId = item.AccountId,
            ExternalKey = item.Row.Key, BookingDate = item.Row.BookingDate, AmountMinor = item.Row.Minor,
            OriginalAmount = item.Row.OriginalAmount, SourceLocation = $"row:{item.Row.Row}", Reference = item.Row.Reference,
            CounterpartyKey = item.Row.Counterparty, Description = item.Row.Description
        }));
        db.MarketplaceRecords.AddRange(analysis.MarketplaceToInsert.Select(item => new MarketplaceRecord
        {
            OrganizationId = batch.OrganizationId, ImportBatchId = batch.Id, Source = batch.Source,
            Marketplace = item.Row.Identity.Marketplace, Merchant = item.Row.Identity.Merchant,
            Kind = item.Row.Identity.Kind, Key = item.Row.Identity.Key, OrderKey = item.Row.OrderKey,
            SettlementKey = item.Row.SettlementKey, EventDate = item.Row.EventDate, BookingDate = item.Row.BookingDate,
            AmountMinor = item.Row.AmountMinor, GrossMinor = item.Row.Reported?.Gross ?? 0,
            CommissionMinor = item.Row.Reported?.Commission ?? 0, ProcessingMinor = item.Row.Reported?.Processing ?? 0,
            FixedMinor = item.Row.Reported?.Fixed ?? 0, RefundMinor = item.Row.Reported?.Refund ?? 0,
            OtherMinor = item.Row.Reported?.Other ?? 0, RefundMode = item.Row.Mode, BankAccountId = item.AccountId,
            BankSource = item.Row.BankSource, SourceReference = item.Row.Reference, OriginalValues = item.Row.Originals, Row = item.Row.Row
        }));
        return batch.Id;
    }

    private static async Task<IResult> HistoryAsync(Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct)
    {
        var query = from batch in db.ImportBatches.AsNoTracking()
                    join file in db.ImportedFiles on batch.Id equals file.ImportBatchId
                    where batch.OrganizationId == organizationId
                    orderby batch.RecordedAt descending, batch.Id
                    select new { batch.Id, batch.Source, batch.Sha256, batch.ParserVersion, batch.RecordedAt, file.Format, file.Inserted, file.Duplicates };
        return Results.Ok(await query.Page(offset, limit).ToListAsync(ct));
    }

    private static async Task<IResult> OriginalAsync(Guid organizationId, Guid batchId, HttpContext context, LedgerLensDbContext db, CancellationToken ct)
    {
        var file = await (from batch in db.ImportBatches.AsNoTracking()
                          join original in db.ImportedFiles on batch.Id equals original.ImportBatchId
                          where batch.OrganizationId == organizationId && batch.Id == batchId
                          select new { original.Format, original.Content }).SingleOrDefaultAsync(ct);
        if (file is null)
            return Results.NotFound();

        var extension = file.Format == ImportFormat.UblTrXml ? "xml" : "csv";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(file.Content, "application/octet-stream", $"source-{batchId:N}.{extension}");
    }

    private static async Task<IResult?> MembershipFailureAsync(LedgerLensDbContext db, Guid organizationId, Guid actor, CancellationToken ct)
    {
        var role = await db.Memberships.Where(value => value.OrganizationId == organizationId && value.UserId == actor)
            .Select(value => (OrganizationRole?)value.Role).SingleOrDefaultAsync(ct);
        return role switch
        {
            OrganizationRole.FinanceAnalyst => null,
            null => Results.NotFound(),
            _ => Results.StatusCode(StatusCodes.Status403Forbidden)
        };
    }

    private static Guid Actor(HttpContext context) => Guid.Parse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
    private static IResult TooLarge() => Results.Problem(title: "The 5 MiB file limit was exceeded.", statusCode: 413);
    private static IResult Expired() => Results.Problem(title: "The import preview has expired.", statusCode: 410);
    private static ImportReceipt Receipt(ImportPreview preview, Guid batch) => new(batch, preview.Inserted, preview.Duplicates, preview.IdenticalFile);
}
