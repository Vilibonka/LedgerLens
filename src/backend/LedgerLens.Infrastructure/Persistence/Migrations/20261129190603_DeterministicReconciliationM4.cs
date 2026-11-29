using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerLens.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeterministicReconciliationM4 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_BankTransactions_OrganizationId_Id_BankAccountId_Currency",
                table: "BankTransactions",
                columns: new[] { "OrganizationId", "Id", "BankAccountId", "Currency" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_BankAccounts_OrganizationId_Id",
                table: "BankAccounts",
                columns: new[] { "OrganizationId", "Id" });

            migrationBuilder.CreateTable(
                name: "InvoiceBalances",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    OriginalMinor = table.Column<long>(type: "bigint", nullable: false),
                    RemainingMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceBalances", x => new { x.OrganizationId, x.InvoiceId, x.Currency });
                    table.CheckConstraint("CK_InvoiceBalance_Minor", " \"Currency\" = 'TRY' AND \"OriginalMinor\" > 0 AND \"RemainingMinor\" BETWEEN 0 AND \"OriginalMinor\" ");
                    table.ForeignKey(
                        name: "FK_InvoiceBalances_Invoices_OrganizationId_InvoiceId_Currency",
                        columns: x => new { x.OrganizationId, x.InvoiceId, x.Currency },
                        principalTable: "Invoices",
                        principalColumns: new[] { "OrganizationId", "Id", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrganizationFinanceStates",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationFinanceStates", x => x.OrganizationId);
                    table.CheckConstraint("CK_FinanceState_Revision", "\"Revision\" >= 0");
                    table.ForeignKey(
                        name: "FK_OrganizationFinanceStates_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReconciliationRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Cutoff = table.Column<DateOnly>(type: "date", nullable: false),
                    AlgorithmVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ConfigurationFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FinancialRevision = table.Column<long>(type: "bigint", nullable: false),
                    InputFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ResultFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Allocations = table.Column<int>(type: "integer", nullable: false),
                    Unresolved = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReconciliationRuns", x => x.Id);
                    table.UniqueConstraint("AK_ReconciliationRuns_OrganizationId_Id_BankAccountId", x => new { x.OrganizationId, x.Id, x.BankAccountId });
                    table.CheckConstraint("CK_Run_Counts", " \"FinancialRevision\" >= 0 AND \"Allocations\" >= 0 AND \"Unresolved\" >= 0 ");
                    table.CheckConstraint("CK_Run_Status", " \"Status\" = 'Completed' AND \"CompletedAt\" >= \"StartedAt\" ");
                    table.ForeignKey(
                        name: "FK_ReconciliationRuns_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReconciliationRuns_BankAccounts_OrganizationId_BankAccountId",
                        columns: x => new { x.OrganizationId, x.BankAccountId },
                        principalTable: "BankAccounts",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReconciliationAllocations",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankTransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceBefore = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceAfter = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReconciliationAllocations", x => new { x.OrganizationId, x.BankTransactionId });
                    table.CheckConstraint("CK_ReconciliationAllocation_Minor", " \"Currency\" = 'TRY' AND \"AmountMinor\" > 0 AND \"InvoiceBefore\" > 0 AND \"InvoiceAfter\" >= 0\n AND \"InvoiceBefore\" - \"AmountMinor\" = \"InvoiceAfter\"");
                    table.ForeignKey(
                        name: "FK_ReconciliationAllocations_BankTransactions_OrganizationId_B~",
                        columns: x => new { x.OrganizationId, x.BankTransactionId, x.BankAccountId, x.Currency },
                        principalTable: "BankTransactions",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReconciliationAllocations_Invoices_OrganizationId_InvoiceId~",
                        columns: x => new { x.OrganizationId, x.InvoiceId, x.Currency },
                        principalTable: "Invoices",
                        principalColumns: new[] { "OrganizationId", "Id", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReconciliationAllocations_ReconciliationRuns_OrganizationId~",
                        columns: x => new { x.OrganizationId, x.RunId, x.BankAccountId },
                        principalTable: "ReconciliationRuns",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReconciliationRunEvidence",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Snapshot = table.Column<string>(type: "text", nullable: false),
                    Outcome = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReconciliationRunEvidence", x => x.RunId);
                    table.ForeignKey(
                        name: "FK_ReconciliationRunEvidence_ReconciliationRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "ReconciliationRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_OrganizationId_IssueDate",
                table: "Invoices",
                columns: new[] { "OrganizationId", "IssueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_OrganizationId_BankAccountId_BookingDate",
                table: "BankTransactions",
                columns: new[] { "OrganizationId", "BankAccountId", "BookingDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_BankTransactionId_~",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "BankTransactionId", "BankAccountId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_InvoiceId_Currency",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "InvoiceId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationAllocations_OrganizationId_RunId_BankAccountId",
                table: "ReconciliationAllocations",
                columns: new[] { "OrganizationId", "RunId", "BankAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationRuns_ActorId",
                table: "ReconciliationRuns",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationRuns_OrganizationId_BankAccountId",
                table: "ReconciliationRuns",
                columns: new[] { "OrganizationId", "BankAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationRuns_OrganizationId_CompletedAt_Id",
                table: "ReconciliationRuns",
                columns: new[] { "OrganizationId", "CompletedAt", "Id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "IX_ReconciliationRuns_OrganizationId_RequestId",
                table: "ReconciliationRuns",
                columns: new[] { "OrganizationId", "RequestId" },
                unique: true);

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE ON "OrganizationFinanceStates" TO ledgerlens_runtime;
                GRANT SELECT, INSERT ON "ReconciliationRuns", "ReconciliationRunEvidence", "ReconciliationAllocations" TO ledgerlens_runtime;
                GRANT SELECT ON "InvoiceBalances" TO ledgerlens_runtime;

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_ReconciliationAllocation_Balance" ON public."ReconciliationAllocations";
                DROP FUNCTION public.apply_reconciliation_allocation();
                """);

            migrationBuilder.DropTable(
                name: "InvoiceBalances");

            migrationBuilder.DropTable(
                name: "OrganizationFinanceStates");

            migrationBuilder.DropTable(
                name: "ReconciliationAllocations");

            migrationBuilder.DropTable(
                name: "ReconciliationRunEvidence");

            migrationBuilder.DropTable(
                name: "ReconciliationRuns");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_OrganizationId_IssueDate",
                table: "Invoices");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_BankTransactions_OrganizationId_Id_BankAccountId_Currency",
                table: "BankTransactions");

            migrationBuilder.DropIndex(
                name: "IX_BankTransactions_OrganizationId_BankAccountId_BookingDate",
                table: "BankTransactions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_BankAccounts_OrganizationId_Id",
                table: "BankAccounts");
        }
    }
}
