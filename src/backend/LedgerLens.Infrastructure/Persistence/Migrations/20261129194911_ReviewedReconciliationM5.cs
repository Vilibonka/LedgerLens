using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerLens.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewedReconciliationM5 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_ReconciliationAllocations",
                table: "ReconciliationAllocations");

            migrationBuilder.AddColumn<Guid>(
                name: "Id",
                table: "ReconciliationAllocations",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE public."ReconciliationAllocations" SET "Id" = pg_catalog.gen_random_uuid();
                ALTER TABLE public."ReconciliationAllocations" ALTER COLUMN "Id" SET NOT NULL;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "ReviewDecisionId",
                table: "ReconciliationAllocations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ReconciliationAllocations_OrganizationId_BankAccountId_Id",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankAccountId", "Id" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_ReconciliationAllocations",
                table: "ReconciliationAllocations",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "InvestigationCases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ConditionKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LatestRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    HasCandidates = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestigationCases", x => x.Id);
                    table.UniqueConstraint("AK_InvestigationCases_OrganizationId_BankAccountId_Id", x => new { x.OrganizationId, x.BankAccountId, x.Id });
                    table.CheckConstraint("CK_InvestigationCase_State", " \"Version\" >= 0 AND \"Status\" IN ('Open', 'EvidenceRequested', 'Resolved') AND \"ObservedAt\" >= \"OpenedAt\" ");
                    table.ForeignKey(
                        name: "FK_InvestigationCases_ReconciliationRuns_OrganizationId_Latest~",
                        columns: x => new { x.OrganizationId, x.LatestRunId, x.BankAccountId },
                        principalTable: "ReconciliationRuns",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentBalances",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankTransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    OriginalMinor = table.Column<long>(type: "bigint", nullable: false),
                    RemainingMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentBalances", x => new { x.OrganizationId, x.BankTransactionId, x.BankAccountId, x.Currency });
                    table.CheckConstraint("CK_PaymentBalance_Minor", " \"Currency\" = 'TRY' AND \"OriginalMinor\" > 0 AND \"RemainingMinor\" BETWEEN 0 AND \"OriginalMinor\" ");
                    table.ForeignKey(
                        name: "FK_PaymentBalances_BankTransactions_OrganizationId_BankTransac~",
                        columns: x => new { x.OrganizationId, x.BankTransactionId, x.BankAccountId, x.Currency },
                        principalTable: "BankTransactions",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RejectedImportEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankTransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    UploadSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Row = table.Column<int>(type: "integer", nullable: false),
                    ClaimedMinor = table.Column<long>(type: "bigint", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RejectedImportEvidence", x => x.Id);
                    table.CheckConstraint("CK_RejectedImportEvidence_Scope", " \"Currency\" = 'TRY' AND \"Row\" > 0 AND ((\"InvoiceId\" IS NOT NULL AND \"BankTransactionId\" IS NULL AND \"BankAccountId\" IS NULL)\n    OR (\"InvoiceId\" IS NULL AND \"BankTransactionId\" IS NOT NULL AND \"BankAccountId\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_RejectedImportEvidence_BankTransactions_OrganizationId_Bank~",
                        columns: x => new { x.OrganizationId, x.BankTransactionId, x.BankAccountId, x.Currency },
                        principalTable: "BankTransactions",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RejectedImportEvidence_Invoices_OrganizationId_InvoiceId_Cu~",
                        columns: x => new { x.OrganizationId, x.InvoiceId, x.Currency },
                        principalTable: "Invoices",
                        principalColumns: new[] { "OrganizationId", "Id", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvestigationObservations",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AlgorithmVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Evidence = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestigationObservations", x => new { x.OrganizationId, x.BankAccountId, x.CaseId, x.RunId });
                    table.ForeignKey(
                        name: "FK_InvestigationObservations_InvestigationCases_OrganizationId~",
                        columns: x => new { x.OrganizationId, x.BankAccountId, x.CaseId },
                        principalTable: "InvestigationCases",
                        principalColumns: new[] { "OrganizationId", "BankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvestigationObservations_ReconciliationRuns_OrganizationId~",
                        columns: x => new { x.OrganizationId, x.RunId, x.BankAccountId },
                        principalTable: "ReconciliationRuns",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvestigationDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    IntentFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Action = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    BeforeStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AfterStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CaseVersion = table.Column<int>(type: "integer", nullable: false),
                    FinancialRevision = table.Column<long>(type: "bigint", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Details = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestigationDecisions", x => x.Id);
                    table.UniqueConstraint("AK_InvestigationDecisions_OrganizationId_BankAccountId_Id", x => new { x.OrganizationId, x.BankAccountId, x.Id });
                    table.UniqueConstraint("AK_InvestigationDecisions_OrganizationId_BankAccountId_RunId_Id", x => new { x.OrganizationId, x.BankAccountId, x.RunId, x.Id });
                    table.CheckConstraint("CK_InvestigationDecision_Version", " \"CaseVersion\" > 0 AND \"FinancialRevision\" >= 0 AND length(btrim(\"Reason\")) > 0 ");
                    table.ForeignKey(
                        name: "FK_InvestigationDecisions_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvestigationDecisions_InvestigationObservations_Organizati~",
                        columns: x => new { x.OrganizationId, x.BankAccountId, x.CaseId, x.RunId },
                        principalTable: "InvestigationObservations",
                        principalColumns: new[] { "OrganizationId", "BankAccountId", "CaseId", "RunId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AllocationReversals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AllocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewDecisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationReversals", x => x.Id);
                    table.CheckConstraint("CK_AllocationReversal_Minor", " \"AmountMinor\" > 0 ");
                    table.ForeignKey(
                        name: "FK_AllocationReversals_InvestigationDecisions_OrganizationId_B~",
                        columns: x => new { x.OrganizationId, x.BankAccountId, x.ReviewDecisionId },
                        principalTable: "InvestigationDecisions",
                        principalColumns: new[] { "OrganizationId", "BankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationReversals_ReconciliationAllocations_OrganizationI~",
                        columns: x => new { x.OrganizationId, x.BankAccountId, x.AllocationId },
                        principalTable: "ReconciliationAllocations",
                        principalColumns: new[] { "OrganizationId", "BankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_BankAccountId_RunI~",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankAccountId", "RunId", "ReviewDecisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_BankTransactionId",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankTransactionId" },
                unique: true,
                filter: " \"ReviewDecisionId\" IS NULL ");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationReversals_OrganizationId_BankAccountId_Allocation~",
                table: "AllocationReversals",
                columns: new[] { "OrganizationId", "BankAccountId", "AllocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationReversals_OrganizationId_BankAccountId_ReviewDeci~",
                table: "AllocationReversals",
                columns: new[] { "OrganizationId", "BankAccountId", "ReviewDecisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationCases_OrganizationId_BankAccountId_Kind_Condit~",
                table: "InvestigationCases",
                columns: new[] { "OrganizationId", "BankAccountId", "Kind", "ConditionKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationCases_OrganizationId_LatestRunId_BankAccountId",
                table: "InvestigationCases",
                columns: new[] { "OrganizationId", "LatestRunId", "BankAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationCases_OrganizationId_ObservedAt_Id",
                table: "InvestigationCases",
                columns: new[] { "OrganizationId", "ObservedAt", "Id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationDecisions_ActorId",
                table: "InvestigationDecisions",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationDecisions_OrganizationId_BankAccountId_CaseId_~",
                table: "InvestigationDecisions",
                columns: new[] { "OrganizationId", "BankAccountId", "CaseId", "CaseVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationDecisions_OrganizationId_BankAccountId_CaseId~1",
                table: "InvestigationDecisions",
                columns: new[] { "OrganizationId", "BankAccountId", "CaseId", "RunId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationDecisions_OrganizationId_RequestId",
                table: "InvestigationDecisions",
                columns: new[] { "OrganizationId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvestigationObservations_OrganizationId_RunId_BankAccountId",
                table: "InvestigationObservations",
                columns: new[] { "OrganizationId", "RunId", "BankAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_RejectedImportEvidence_OrganizationId_BankTransactionId",
                table: "RejectedImportEvidence",
                columns: new[] { "OrganizationId", "BankTransactionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RejectedImportEvidence_OrganizationId_BankTransactionId_Ban~",
                table: "RejectedImportEvidence",
                columns: new[] { "OrganizationId", "BankTransactionId", "BankAccountId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_RejectedImportEvidence_OrganizationId_InvoiceId",
                table: "RejectedImportEvidence",
                columns: new[] { "OrganizationId", "InvoiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RejectedImportEvidence_OrganizationId_InvoiceId_Currency",
                table: "RejectedImportEvidence",
                columns: new[] { "OrganizationId", "InvoiceId", "Currency" });

            migrationBuilder.AddForeignKey(
                name: "FK_ReconciliationAllocations_InvestigationDecisions_Organizati~",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankAccountId", "RunId", "ReviewDecisionId" },
                principalTable: "InvestigationDecisions",
                principalColumns: new[] { "OrganizationId", "BankAccountId", "RunId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                GRANT SELECT ON public."PaymentBalances" TO ledgerlens_runtime;
                GRANT SELECT, INSERT ON public."AllocationReversals", public."InvestigationCases", public."InvestigationObservations",
                    public."InvestigationDecisions", public."RejectedImportEvidence" TO ledgerlens_runtime;
                GRANT UPDATE ("ObservedAt", "LatestRunId", "HasCandidates", "Status", "Version")
                    ON public."InvestigationCases" TO ledgerlens_runtime;

                INSERT INTO public."PaymentBalances"
                    ("OrganizationId", "BankTransactionId", "BankAccountId", "Currency", "OriginalMinor", "RemainingMinor")
                SELECT allocation."OrganizationId", allocation."BankTransactionId", allocation."BankAccountId",
                    allocation."Currency", payment."AmountMinor", payment."AmountMinor" - allocation."AmountMinor"
                FROM public."ReconciliationAllocations" AS allocation
                JOIN public."BankTransactions" AS payment
                  ON (payment."OrganizationId", payment."Id", payment."BankAccountId", payment."Currency")
                   = (allocation."OrganizationId", allocation."BankTransactionId", allocation."BankAccountId", allocation."Currency");

                DROP TRIGGER "TR_ReconciliationAllocation_Balance" ON public."ReconciliationAllocations";

                CREATE OR REPLACE FUNCTION public.apply_reconciliation_allocation() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $ledger$
                BEGIN
                    IF NEW."ReviewDecisionId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM public."InvestigationDecisions" AS decision
                        WHERE (decision."OrganizationId", decision."BankAccountId", decision."RunId", decision."Id")
                            = (NEW."OrganizationId", NEW."BankAccountId", NEW."RunId", NEW."ReviewDecisionId")
                          AND decision."Action" IN ('Allocate', 'ConfirmCandidate')
                    ) THEN
                        RAISE EXCEPTION 'Allocation requires a scoped posting decision.' USING ERRCODE = '23514';
                    END IF;

                    INSERT INTO public."PaymentBalances"
                        ("OrganizationId", "BankTransactionId", "BankAccountId", "Currency", "OriginalMinor", "RemainingMinor")
                    SELECT payment."OrganizationId", payment."Id", payment."BankAccountId", payment."Currency",
                        payment."AmountMinor", payment."AmountMinor"
                    FROM public."BankTransactions" AS payment
                    JOIN public."BankAccounts" AS account
                      ON (account."OrganizationId", account."Id", account."Source", account."Currency")
                       = (payment."OrganizationId", payment."BankAccountId", payment."Source", payment."Currency")
                    WHERE (payment."OrganizationId", payment."Id", payment."BankAccountId", payment."Currency")
                        = (NEW."OrganizationId", NEW."BankTransactionId", NEW."BankAccountId", NEW."Currency")
                      AND payment."AmountMinor" > 0
                    ON CONFLICT DO NOTHING;

                    IF NEW."ReviewDecisionId" IS NULL AND NOT FOUND THEN
                        RAISE EXCEPTION 'Automatic allocation requires unused bank funds.' USING ERRCODE = '23514';
                    END IF;

                    UPDATE public."PaymentBalances" AS balance
                    SET "RemainingMinor" = balance."RemainingMinor" - NEW."AmountMinor"
                    WHERE (balance."OrganizationId", balance."BankTransactionId", balance."BankAccountId", balance."Currency")
                        = (NEW."OrganizationId", NEW."BankTransactionId", NEW."BankAccountId", NEW."Currency")
                      AND balance."RemainingMinor" >= NEW."AmountMinor"
                      AND (NEW."ReviewDecisionId" IS NOT NULL OR balance."OriginalMinor" = NEW."AmountMinor");
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Allocation exceeds eligible bank funds.' USING ERRCODE = '23514';
                    END IF;

                    INSERT INTO public."InvoiceBalances" ("OrganizationId", "InvoiceId", "Currency", "OriginalMinor", "RemainingMinor")
                    SELECT invoice."OrganizationId", invoice."Id", invoice."Currency", invoice."PayableMinor", invoice."PayableMinor"
                    FROM public."Invoices" AS invoice
                    WHERE (invoice."OrganizationId", invoice."Id", invoice."Currency")
                        = (NEW."OrganizationId", NEW."InvoiceId", NEW."Currency")
                      AND invoice."Source" = 'ubl-tr'
                    ON CONFLICT DO NOTHING;

                    UPDATE public."InvoiceBalances" AS balance
                    SET "RemainingMinor" = balance."RemainingMinor" - NEW."AmountMinor"
                    WHERE (balance."OrganizationId", balance."InvoiceId", balance."Currency")
                        = (NEW."OrganizationId", NEW."InvoiceId", NEW."Currency")
                      AND balance."OriginalMinor" >= NEW."InvoiceBefore" AND balance."RemainingMinor" >= NEW."AmountMinor"
                      AND (NEW."ReviewDecisionId" IS NULL OR balance."RemainingMinor" = NEW."InvoiceBefore");
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Allocation exceeds the invoice balance.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ledger$;
                CREATE TRIGGER "00_ReconciliationAllocation_Balance" AFTER INSERT ON public."ReconciliationAllocations"
                FOR EACH ROW EXECUTE FUNCTION public.apply_reconciliation_allocation();

                CREATE FUNCTION public.apply_allocation_reversal() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $ledger$
                DECLARE
                    original public."ReconciliationAllocations"%ROWTYPE;
                BEGIN
                    SELECT allocation.* INTO STRICT original FROM public."ReconciliationAllocations" AS allocation
                    WHERE (allocation."OrganizationId", allocation."BankAccountId", allocation."Id")
                        = (NEW."OrganizationId", NEW."BankAccountId", NEW."AllocationId");

                    IF NEW."AmountMinor" > original."AmountMinor" OR NOT EXISTS (
                        SELECT 1 FROM public."InvestigationDecisions" AS decision
                        WHERE (decision."OrganizationId", decision."BankAccountId", decision."Id")
                            = (NEW."OrganizationId", NEW."BankAccountId", NEW."ReviewDecisionId")
                          AND decision."Action" = 'Reverse'
                    ) THEN
                        RAISE EXCEPTION 'Reversal requires a scoped decision and an eligible amount.' USING ERRCODE = '23514';
                    END IF;

                    UPDATE public."PaymentBalances" AS balance
                    SET "RemainingMinor" = balance."RemainingMinor" + NEW."AmountMinor"
                    WHERE (balance."OrganizationId", balance."BankTransactionId", balance."BankAccountId", balance."Currency")
                        = (original."OrganizationId", original."BankTransactionId", original."BankAccountId", original."Currency")
                      AND balance."OriginalMinor" - balance."RemainingMinor" >= NEW."AmountMinor";
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reversal exceeds posted bank funds.' USING ERRCODE = '23514';
                    END IF;

                    -- The preceding update serializes all reversals of this bank transaction before summing its immutable postings.
                    IF (SELECT sum(reversal."AmountMinor") FROM public."AllocationReversals" AS reversal
                        WHERE (reversal."OrganizationId", reversal."BankAccountId", reversal."AllocationId")
                            = (NEW."OrganizationId", NEW."BankAccountId", NEW."AllocationId")) > original."AmountMinor" THEN
                        RAISE EXCEPTION 'Reversal exceeds its original allocation.' USING ERRCODE = '23514';
                    END IF;

                    UPDATE public."InvoiceBalances" AS balance
                    SET "RemainingMinor" = balance."RemainingMinor" + NEW."AmountMinor"
                    WHERE (balance."OrganizationId", balance."InvoiceId", balance."Currency")
                        = (original."OrganizationId", original."InvoiceId", original."Currency")
                      AND balance."OriginalMinor" - balance."RemainingMinor" >= NEW."AmountMinor";
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reversal exceeds posted invoice funds.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ledger$;
                REVOKE ALL ON FUNCTION public.apply_allocation_reversal() FROM PUBLIC;
                CREATE TRIGGER "00_AllocationReversal_Balance" AFTER INSERT ON public."AllocationReversals"
                FOR EACH ROW EXECUTE FUNCTION public.apply_allocation_reversal();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ledger$
                BEGIN
                    IF EXISTS (SELECT 1 FROM public."InvestigationCases")
                       OR EXISTS (SELECT 1 FROM public."RejectedImportEvidence")
                       OR EXISTS (SELECT 1 FROM public."ReconciliationRuns" WHERE "AlgorithmVersion" <> 'exact-reference-v1') THEN
                        RAISE EXCEPTION 'M5 review history requires preserving this database or restoring a pre-M5 backup.';
                    END IF;
                END;
                $ledger$;
                DROP TRIGGER "00_AllocationReversal_Balance" ON public."AllocationReversals";
                DROP FUNCTION public.apply_allocation_reversal();
                DROP TRIGGER "00_ReconciliationAllocation_Balance" ON public."ReconciliationAllocations";
                DROP FUNCTION public.apply_reconciliation_allocation();

                CREATE FUNCTION public.apply_reconciliation_allocation() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $ledger$
                BEGIN
                    IF NEW."AmountMinor" <= 0 OR NOT EXISTS (
                        SELECT 1 FROM public."BankTransactions" AS payment
                        WHERE payment."OrganizationId" = NEW."OrganizationId"
                          AND payment."Id" = NEW."BankTransactionId"
                          AND payment."BankAccountId" = NEW."BankAccountId"
                          AND payment."Currency" = NEW."Currency"
                          AND payment."AmountMinor" = NEW."AmountMinor"
                    ) THEN
                        RAISE EXCEPTION 'Allocation exceeds eligible bank funds.' USING ERRCODE = '23514';
                    END IF;

                    INSERT INTO public."InvoiceBalances" ("OrganizationId", "InvoiceId", "Currency", "OriginalMinor", "RemainingMinor")
                    SELECT invoice."OrganizationId", invoice."Id", invoice."Currency", invoice."PayableMinor", invoice."PayableMinor"
                    FROM public."Invoices" AS invoice
                    WHERE invoice."OrganizationId" = NEW."OrganizationId"
                      AND invoice."Id" = NEW."InvoiceId" AND invoice."Currency" = NEW."Currency"
                    ON CONFLICT ("OrganizationId", "InvoiceId", "Currency") DO NOTHING;

                    UPDATE public."InvoiceBalances" AS balance
                    SET "RemainingMinor" = balance."RemainingMinor" - NEW."AmountMinor"
                    WHERE balance."OrganizationId" = NEW."OrganizationId"
                      AND balance."InvoiceId" = NEW."InvoiceId" AND balance."Currency" = NEW."Currency"
                      AND balance."OriginalMinor" >= NEW."InvoiceBefore"
                      AND balance."RemainingMinor" >= NEW."AmountMinor";
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Allocation exceeds the invoice balance.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ledger$;
                REVOKE ALL ON FUNCTION public.apply_reconciliation_allocation() FROM PUBLIC;
                CREATE TRIGGER "TR_ReconciliationAllocation_Balance"
                BEFORE INSERT ON public."ReconciliationAllocations"
                FOR EACH ROW EXECUTE FUNCTION public.apply_reconciliation_allocation();
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ReconciliationAllocations_InvestigationDecisions_Organizati~",
                table: "ReconciliationAllocations");

            migrationBuilder.DropTable(
                name: "AllocationReversals");

            migrationBuilder.DropTable(
                name: "PaymentBalances");

            migrationBuilder.DropTable(
                name: "RejectedImportEvidence");

            migrationBuilder.DropTable(
                name: "InvestigationDecisions");

            migrationBuilder.DropTable(
                name: "InvestigationObservations");

            migrationBuilder.DropTable(
                name: "InvestigationCases");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_ReconciliationAllocations_OrganizationId_BankAccountId_Id",
                table: "ReconciliationAllocations");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ReconciliationAllocations",
                table: "ReconciliationAllocations");

            migrationBuilder.DropIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_BankAccountId_RunI~",
                table: "ReconciliationAllocations");

            migrationBuilder.DropIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_BankTransactionId",
                table: "ReconciliationAllocations");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "ReconciliationAllocations");

            migrationBuilder.DropColumn(
                name: "ReviewDecisionId",
                table: "ReconciliationAllocations");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ReconciliationAllocations",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankTransactionId" });
        }
    }
}
