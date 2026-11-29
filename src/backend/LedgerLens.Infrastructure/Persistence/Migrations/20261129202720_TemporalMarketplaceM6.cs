using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerLens.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TemporalMarketplaceM6 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Preview_Format",
                table: "ImportPreviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportedFile_Format",
                table: "ImportedFiles");

            migrationBuilder.CreateTable(
                name: "FinancialRuleDrafts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Marketplace = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Start = table.Column<DateOnly>(type: "date", nullable: false),
                    End = table.Column<DateOnly>(type: "date", nullable: true),
                    Rate = table.Column<decimal>(type: "numeric", nullable: true),
                    FixedMinor = table.Column<long>(type: "bigint", nullable: true),
                    Rounding = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SupersedesId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialRuleDrafts", x => x.Id);
                    table.UniqueConstraint("AK_FinancialRuleDrafts_OrganizationId_Marketplace_Kind_Id", x => new { x.OrganizationId, x.Marketplace, x.Kind, x.Id });
                    table.CheckConstraint("CK_FinancialRuleDraft_Terms", "\"Marketplace\" ~ '^[a-zA-Z0-9_-]{1,48}$' AND (\"End\" IS NULL OR \"End\" > \"Start\")\nAND \"Rounding\" IN ('AwayFromZero', 'ToEven') AND length(btrim(\"Reason\")) > 0\nAND ((\"Kind\" IN ('Commission', 'Processing', 'Refund') AND \"Rate\" IS NOT NULL AND \"Rate\" BETWEEN 0 AND 1\n      AND scale(\"Rate\") <= 8 AND \"FixedMinor\" IS NULL)\n  OR (\"Kind\" IN ('TransactionFee', 'OtherDeduction') AND \"Rate\" IS NULL AND \"FixedMinor\" IS NOT NULL AND \"FixedMinor\" >= 0))");
                    table.ForeignKey(
                        name: "FK_FinancialRuleDrafts_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialRuleDrafts_FinancialRuleDrafts_OrganizationId_Mark~",
                        columns: x => new { x.OrganizationId, x.Marketplace, x.Kind, x.SupersedesId },
                        principalTable: "FinancialRuleDrafts",
                        principalColumns: new[] { "OrganizationId", "Marketplace", "Kind", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialRuleDrafts_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceCalculations",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Marketplace = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Merchant = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    SettlementKey = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    IntentFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceCalculations", x => x.RunId);
                    table.ForeignKey(
                        name: "FK_MarketplaceCalculations_ReconciliationRuns_OrganizationId_R~",
                        columns: x => new { x.OrganizationId, x.RunId, x.BankAccountId },
                        principalTable: "ReconciliationRuns",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Marketplace = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Merchant = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Key = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    OrderKey = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true),
                    SettlementKey = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true),
                    EventDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BookingDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    GrossMinor = table.Column<long>(type: "bigint", nullable: false),
                    CommissionMinor = table.Column<long>(type: "bigint", nullable: false),
                    ProcessingMinor = table.Column<long>(type: "bigint", nullable: false),
                    FixedMinor = table.Column<long>(type: "bigint", nullable: false),
                    RefundMinor = table.Column<long>(type: "bigint", nullable: false),
                    OtherMinor = table.Column<long>(type: "bigint", nullable: false),
                    RefundMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankSource = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceReference = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    OriginalValues = table.Column<string>(type: "text", nullable: false),
                    Row = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceRecords", x => x.Id);
                    table.UniqueConstraint("AK_MarketplaceRecords_OrganizationId_Id_Currency", x => new { x.OrganizationId, x.Id, x.Currency });
                    table.CheckConstraint("CK_MarketplaceRecord_Scope", "\"Currency\" = 'TRY' AND \"Source\" = 'marketplace-csv-v1' AND \"Row\" > 1\nAND \"Marketplace\" ~ '^[a-zA-Z0-9_-]{1,48}$' AND \"Merchant\" ~ '^[a-zA-Z0-9_-]{1,48}$'\nAND \"Key\" ~ '^[a-zA-Z0-9_-]{1,48}$'");
                    table.CheckConstraint("CK_MarketplaceRecord_Type", "\"GrossMinor\" >= 0 AND \"CommissionMinor\" >= 0 AND \"ProcessingMinor\" >= 0\nAND \"FixedMinor\" >= 0 AND \"RefundMinor\" >= 0 AND \"OtherMinor\" >= 0\nAND (\"BookingDate\" IS NULL OR \"BookingDate\" >= \"EventDate\")\nAND ((\"Kind\" = 'Order' AND \"OrderKey\" IS NULL AND \"SettlementKey\" IS NOT NULL AND \"AmountMinor\" > 0\n      AND \"RefundMode\" IS NULL AND \"BankAccountId\" IS NULL AND \"BankSource\" IS NULL AND \"BookingDate\" IS NULL)\n  OR (\"Kind\" = 'Settlement' AND \"OrderKey\" IS NULL AND \"SettlementKey\" IS NULL\n      AND \"RefundMode\" IS NULL AND \"BankAccountId\" IS NOT NULL AND \"BankSource\" IS NOT NULL)\n  OR (\"Kind\" = 'Refund' AND \"OrderKey\" IS NOT NULL AND \"AmountMinor\" > 0 AND \"BookingDate\" IS NULL\n      AND ((\"RefundMode\" = 'Settlement' AND \"SettlementKey\" IS NOT NULL AND \"BankAccountId\" IS NULL AND \"BankSource\" IS NULL)\n        OR (\"RefundMode\" = 'Cash' AND \"SettlementKey\" IS NULL AND \"BankAccountId\" IS NOT NULL AND \"BankSource\" IS NOT NULL))\n      AND \"RefundMode\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_MarketplaceRecords_BankAccounts_OrganizationId_BankAccountI~",
                        columns: x => new { x.OrganizationId, x.BankAccountId, x.Currency, x.BankSource },
                        principalTable: "BankAccounts",
                        principalColumns: new[] { "OrganizationId", "Id", "Currency", "Source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarketplaceRecords_ImportBatches_OrganizationId_ImportBatch~",
                        columns: x => new { x.OrganizationId, x.ImportBatchId, x.Source },
                        principalTable: "ImportBatches",
                        principalColumns: new[] { "OrganizationId", "Id", "Source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinancialRulePublications",
                columns: table => new
                {
                    DraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Marketplace = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PublishedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialRulePublications", x => x.DraftId);
                    table.ForeignKey(
                        name: "FK_FinancialRulePublications_AspNetUsers_PublishedBy",
                        column: x => x.PublishedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialRulePublications_FinancialRuleDrafts_OrganizationI~",
                        columns: x => new { x.OrganizationId, x.Marketplace, x.Kind, x.DraftId },
                        principalTable: "FinancialRuleDrafts",
                        principalColumns: new[] { "OrganizationId", "Marketplace", "Kind", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceBankDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankTransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceBankDecisions", x => x.Id);
                    table.CheckConstraint("CK_MarketplaceBankDecision_Action", "\"AmountMinor\" > 0 AND length(btrim(\"Reason\")) > 0 AND \"Currency\" = 'TRY'\nAND ((\"Action\" = 'Deposit' AND \"RunId\" IS NOT NULL) OR (\"Action\" = 'CashRefund' AND \"RunId\" IS NULL))");
                    table.ForeignKey(
                        name: "FK_MarketplaceBankDecisions_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarketplaceBankDecisions_BankTransactions_OrganizationId_Ba~",
                        columns: x => new { x.OrganizationId, x.BankTransactionId, x.BankAccountId, x.Currency },
                        principalTable: "BankTransactions",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarketplaceBankDecisions_MarketplaceRecords_OrganizationId_~",
                        columns: x => new { x.OrganizationId, x.RecordId, x.Currency },
                        principalTable: "MarketplaceRecords",
                        principalColumns: new[] { "OrganizationId", "Id", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarketplaceBankDecisions_ReconciliationRuns_OrganizationId_~",
                        columns: x => new { x.OrganizationId, x.RunId, x.BankAccountId },
                        principalTable: "ReconciliationRuns",
                        principalColumns: new[] { "OrganizationId", "Id", "BankAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Preview_Format",
                table: "ImportPreviews",
                sql: "\"Format\" IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportedFile_Format",
                table: "ImportedFiles",
                sql: "\"Format\" IN (1, 2, 3)");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialRuleDrafts_CreatedBy",
                table: "FinancialRuleDrafts",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialRuleDrafts_OrganizationId_Marketplace_Kind_Superse~",
                table: "FinancialRuleDrafts",
                columns: new[] { "OrganizationId", "Marketplace", "Kind", "SupersedesId" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialRulePublications_OrganizationId_Marketplace_Kind_D~",
                table: "FinancialRulePublications",
                columns: new[] { "OrganizationId", "Marketplace", "Kind", "DraftId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialRulePublications_OrganizationId_Marketplace_Publis~",
                table: "FinancialRulePublications",
                columns: new[] { "OrganizationId", "Marketplace", "PublishedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialRulePublications_PublishedBy",
                table: "FinancialRulePublications",
                column: "PublishedBy");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_ActorId",
                table: "MarketplaceBankDecisions",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_BankTransactionId",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "BankTransactionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_BankTransactionId_B~",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "BankTransactionId", "BankAccountId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_RecordId",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "RecordId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_RecordId_Currency",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "RecordId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_RequestId",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceBankDecisions_OrganizationId_RunId_BankAccountId",
                table: "MarketplaceBankDecisions",
                columns: new[] { "OrganizationId", "RunId", "BankAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceCalculations_OrganizationId_Marketplace_Merchant~",
                table: "MarketplaceCalculations",
                columns: new[] { "OrganizationId", "Marketplace", "Merchant", "SettlementKey" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceCalculations_OrganizationId_RunId_BankAccountId",
                table: "MarketplaceCalculations",
                columns: new[] { "OrganizationId", "RunId", "BankAccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceRecords_OrganizationId_BankAccountId_Currency_Ba~",
                table: "MarketplaceRecords",
                columns: new[] { "OrganizationId", "BankAccountId", "Currency", "BankSource" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceRecords_OrganizationId_ImportBatchId_Source",
                table: "MarketplaceRecords",
                columns: new[] { "OrganizationId", "ImportBatchId", "Source" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceRecords_OrganizationId_Marketplace_Merchant_Kind~",
                table: "MarketplaceRecords",
                columns: new[] { "OrganizationId", "Marketplace", "Merchant", "Kind", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceRecords_OrganizationId_Marketplace_Merchant_Orde~",
                table: "MarketplaceRecords",
                columns: new[] { "OrganizationId", "Marketplace", "Merchant", "OrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceRecords_OrganizationId_Marketplace_Merchant_Sett~",
                table: "MarketplaceRecords",
                columns: new[] { "OrganizationId", "Marketplace", "Merchant", "SettlementKey" });

            migrationBuilder.Sql("""
                CREATE EXTENSION IF NOT EXISTS btree_gist;

                CREATE TABLE public."FinancialRuleIntervals" (
                    "DraftId" uuid PRIMARY KEY REFERENCES public."FinancialRulePublications" ("DraftId") ON DELETE RESTRICT,
                    "OrganizationId" uuid NOT NULL,
                    "Marketplace" varchar(48) NOT NULL,
                    "Kind" varchar(20) NOT NULL,
                    "Effective" daterange NOT NULL,
                    CONSTRAINT "EX_FinancialRuleIntervals_Scope" EXCLUDE USING gist
                        ("OrganizationId" WITH =, "Marketplace" WITH =, "Kind" WITH =, "Effective" WITH &&)
                );

                CREATE FUNCTION public.project_financial_rule() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $rule$
                DECLARE
                    draft public."FinancialRuleDrafts"%ROWTYPE;
                    previous daterange;
                    previous_time timestamptz;
                BEGIN
                    SELECT * INTO STRICT draft FROM public."FinancialRuleDrafts" WHERE "Id" = NEW."DraftId";
                    IF NEW."PublishedAt" < draft."CreatedAt" THEN
                        RAISE EXCEPTION 'Publication precedes its draft.' USING ERRCODE = '23514';
                    END IF;
                    IF draft."SupersedesId" IS NOT NULL THEN
                        SELECT interval."Effective", publication."PublishedAt" INTO previous, previous_time
                        FROM public."FinancialRuleIntervals" AS interval
                        JOIN public."FinancialRulePublications" AS publication ON interval."DraftId" = publication."DraftId"
                        WHERE interval."DraftId" = draft."SupersedesId" FOR UPDATE OF interval;

                        IF previous IS NULL OR NEW."PublishedAt" <= previous_time
                            OR draft."Start" < lower(previous) OR NOT previous @> draft."Start"
                            OR draft."End" IS DISTINCT FROM upper(previous)
                            OR EXISTS (
                                SELECT 1 FROM public."FinancialRuleDrafts" AS successor
                                JOIN public."FinancialRulePublications" AS published ON successor."Id" = published."DraftId"
                                WHERE successor."SupersedesId" = draft."SupersedesId" AND successor."Id" <> draft."Id"
                            ) THEN
                            RAISE EXCEPTION 'Invalid or stale rule supersession.' USING ERRCODE = '23514';
                        END IF;

                        IF draft."Start" = lower(previous) THEN
                            DELETE FROM public."FinancialRuleIntervals" WHERE "DraftId" = draft."SupersedesId";
                        ELSE
                            UPDATE public."FinancialRuleIntervals"
                            SET "Effective" = daterange(lower(previous), draft."Start", '[)')
                            WHERE "DraftId" = draft."SupersedesId";
                        END IF;
                    END IF;

                    INSERT INTO public."FinancialRuleIntervals" VALUES
                        (NEW."DraftId", NEW."OrganizationId", NEW."Marketplace", NEW."Kind", daterange(draft."Start", draft."End", '[)'));
                    RETURN NEW;
                END;
                $rule$;
                REVOKE ALL ON FUNCTION public.project_financial_rule() FROM PUBLIC;
                CREATE TRIGGER "FinancialRulePublicationIntervals" AFTER INSERT ON public."FinancialRulePublications"
                    FOR EACH ROW EXECUTE FUNCTION public.project_financial_rule();

                CREATE TABLE public."MarketplaceRefundTotals" (
                    "OrderId" uuid PRIMARY KEY REFERENCES public."MarketplaceRecords" ("Id") ON DELETE RESTRICT,
                    "RefundedMinor" bigint NOT NULL CHECK ("RefundedMinor" > 0)
                );

                CREATE FUNCTION public.validate_marketplace_records() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $record$
                DECLARE
                    sale public."MarketplaceRecords"%ROWTYPE;
                BEGIN
                    PERFORM pg_advisory_xact_lock(hashtextextended(CAST(NEW."OrganizationId" AS text), 0));
                    IF NEW."Kind" = 'Refund' THEN
                        SELECT * INTO sale FROM public."MarketplaceRecords"
                        WHERE ("OrganizationId", "Marketplace", "Merchant", "Kind", "Key") =
                            (NEW."OrganizationId", NEW."Marketplace", NEW."Merchant", 'Order', NEW."OrderKey");
                        IF sale."Id" IS NULL OR sale."EventDate" > NEW."EventDate" OR NEW."AmountMinor" > sale."AmountMinor" THEN
                            RAISE EXCEPTION 'Refund requires an eligible scoped order.' USING ERRCODE = '23514', CONSTRAINT = 'MarketplaceRefundCapacity';
                        END IF;
                        INSERT INTO public."MarketplaceRefundTotals" AS total ("OrderId", "RefundedMinor")
                        VALUES (sale."Id", NEW."AmountMinor")
                        ON CONFLICT ("OrderId") DO UPDATE
                            SET "RefundedMinor" = total."RefundedMinor" + EXCLUDED."RefundedMinor"
                            WHERE sale."AmountMinor" - total."RefundedMinor" >= EXCLUDED."RefundedMinor";
                        IF NOT FOUND THEN
                            RAISE EXCEPTION 'Refunds exceed the original order gross.' USING ERRCODE = '23514', CONSTRAINT = 'MarketplaceRefundCapacity';
                        END IF;
                    END IF;

                    IF (NEW."SettlementKey" IS NOT NULL AND EXISTS (
                        SELECT 1 FROM public."MarketplaceRecords"
                        WHERE ("OrganizationId", "Marketplace", "Merchant", "Kind", "Key") =
                            (NEW."OrganizationId", NEW."Marketplace", NEW."Merchant", 'Settlement', NEW."SettlementKey")
                          AND "EventDate" < NEW."EventDate"
                    )) OR (NEW."Kind" = 'Settlement' AND EXISTS (
                        SELECT 1 FROM public."MarketplaceRecords"
                        WHERE ("OrganizationId", "Marketplace", "Merchant", "SettlementKey") =
                            (NEW."OrganizationId", NEW."Marketplace", NEW."Merchant", NEW."Key")
                          AND "EventDate" > NEW."EventDate"
                    )) THEN
                        RAISE EXCEPTION 'Settlement precedes an assigned event.' USING ERRCODE = '23514', CONSTRAINT = 'MarketplaceRefundCapacity';
                    END IF;
                    RETURN NEW;
                END;
                $record$;
                REVOKE ALL ON FUNCTION public.validate_marketplace_records() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER "MarketplaceRefundCapacity" AFTER INSERT ON public."MarketplaceRecords"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.validate_marketplace_records();

                CREATE FUNCTION public.apply_marketplace_bank_decision() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                AS $bank$
                DECLARE
                    record public."MarketplaceRecords"%ROWTYPE;
                    bank public."BankTransactions"%ROWTYPE;
                BEGIN
                    SELECT * INTO STRICT record FROM public."MarketplaceRecords"
                        WHERE ("OrganizationId", "Id", "Currency") = (NEW."OrganizationId", NEW."RecordId", NEW."Currency");
                    SELECT * INTO STRICT bank FROM public."BankTransactions"
                        WHERE ("OrganizationId", "Id", "BankAccountId", "Currency") =
                            (NEW."OrganizationId", NEW."BankTransactionId", NEW."BankAccountId", NEW."Currency");
                    IF record."BankAccountId" IS DISTINCT FROM bank."BankAccountId"
                        OR record."BankSource" IS DISTINCT FROM bank."Source"
                        OR bank."CounterpartyKey" IS DISTINCT FROM record."Merchant"
                        OR bank."BookingDate" < record."EventDate" OR bank."BookingDate" - record."EventDate" > 14
                        OR (record."BookingDate" IS NOT NULL AND bank."BookingDate" <> record."BookingDate")
                        OR record."AmountMinor" <> NEW."AmountMinor"
                        OR EXISTS (SELECT 1 FROM public."RejectedImportEvidence" WHERE "OrganizationId" = NEW."OrganizationId"
                                   AND "BankTransactionId" = bank."Id") THEN
                        RAISE EXCEPTION 'Bank evidence conflicts with the marketplace source.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW."Action" = 'Deposit' THEN
                        IF record."Kind" <> 'Settlement' OR bank."AmountMinor" <> NEW."AmountMinor"
                            OR bank."Reference" IS DISTINCT FROM concat('MKT/', record."Marketplace", '/', record."Merchant", '/', record."Key")
                            OR NOT EXISTS (
                                SELECT 1 FROM public."MarketplaceCalculations" AS calculation
                                WHERE (calculation."OrganizationId", calculation."BankAccountId", calculation."RunId",
                                       calculation."Marketplace", calculation."Merchant", calculation."SettlementKey") =
                                    (NEW."OrganizationId", NEW."BankAccountId", NEW."RunId",
                                     record."Marketplace", record."Merchant", record."Key")
                            ) THEN
                            RAISE EXCEPTION 'Deposit requires scoped source and calculation evidence.' USING ERRCODE = '23514';
                        END IF;
                        INSERT INTO public."PaymentBalances" ("OrganizationId", "BankTransactionId", "BankAccountId", "Currency", "OriginalMinor", "RemainingMinor")
                        VALUES (NEW."OrganizationId", bank."Id", bank."BankAccountId", bank."Currency", bank."AmountMinor", 0)
                        ON CONFLICT DO NOTHING;
                        IF NOT FOUND THEN
                            RAISE EXCEPTION 'Deposit requires unused bank funds.' USING ERRCODE = '23514';
                        END IF;
                    ELSE
                        IF record."Kind" <> 'Refund' OR record."RefundMode" <> 'Cash'
                            OR bank."AmountMinor" <> -NEW."AmountMinor"
                            OR bank."Reference" IS DISTINCT FROM concat('REF/', record."Marketplace", '/', record."Merchant", '/', record."Key")
                            OR NOT EXISTS (
                                SELECT 1 FROM public."MarketplaceRecords" AS sale
                                JOIN public."MarketplaceRecords" AS settlement
                                  ON (settlement."OrganizationId", settlement."Marketplace", settlement."Merchant", settlement."Key") =
                                     (sale."OrganizationId", sale."Marketplace", sale."Merchant", sale."SettlementKey")
                                JOIN public."MarketplaceBankDecisions" AS deposit ON deposit."OrganizationId" = settlement."OrganizationId"
                                    AND deposit."RecordId" = settlement."Id" AND deposit."Action" = 'Deposit'
                                WHERE (sale."OrganizationId", sale."Marketplace", sale."Merchant", sale."Kind", sale."Key") =
                                    (record."OrganizationId", record."Marketplace", record."Merchant", 'Order', record."OrderKey")
                            ) THEN
                            RAISE EXCEPTION 'Cash refund requires an original reconciled sale and a distinct scoped bank debit.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END;
                $bank$;
                REVOKE ALL ON FUNCTION public.apply_marketplace_bank_decision() FROM PUBLIC;
                CREATE TRIGGER "MarketplaceBankDecisionCapacity" AFTER INSERT ON public."MarketplaceBankDecisions"
                    FOR EACH ROW EXECUTE FUNCTION public.apply_marketplace_bank_decision();

                GRANT SELECT, INSERT ON public."MarketplaceRecords", public."FinancialRuleDrafts",
                    public."FinancialRulePublications", public."MarketplaceCalculations", public."MarketplaceBankDecisions" TO ledgerlens_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $guard$
                BEGIN
                    IF EXISTS (SELECT 1 FROM public."MarketplaceRecords")
                        OR EXISTS (SELECT 1 FROM public."MarketplaceCalculations")
                        OR EXISTS (SELECT 1 FROM public."FinancialRuleDrafts")
                        OR EXISTS (SELECT 1 FROM public."ImportedFiles" WHERE "Format" = 3)
                        OR EXISTS (SELECT 1 FROM public."ImportPreviews" WHERE "Format" = 3) THEN
                        RAISE EXCEPTION 'M6 evidence must be retained. Restore from a pre-M6 backup to downgrade.';
                    END IF;
                END;
                $guard$;
                DROP TRIGGER "MarketplaceBankDecisionCapacity" ON public."MarketplaceBankDecisions";
                DROP TRIGGER "MarketplaceRefundCapacity" ON public."MarketplaceRecords";
                DROP TRIGGER "FinancialRulePublicationIntervals" ON public."FinancialRulePublications";
                DROP FUNCTION public.apply_marketplace_bank_decision();
                DROP FUNCTION public.validate_marketplace_records();
                DROP FUNCTION public.project_financial_rule();
                DROP TABLE public."FinancialRuleIntervals", public."MarketplaceRefundTotals";
                """);

            migrationBuilder.DropTable(
                name: "FinancialRulePublications");

            migrationBuilder.DropTable(
                name: "MarketplaceBankDecisions");

            migrationBuilder.DropTable(
                name: "MarketplaceCalculations");

            migrationBuilder.DropTable(
                name: "FinancialRuleDrafts");

            migrationBuilder.DropTable(
                name: "MarketplaceRecords");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Preview_Format",
                table: "ImportPreviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportedFile_Format",
                table: "ImportedFiles");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Preview_Format",
                table: "ImportPreviews",
                sql: "\"Format\" IN (1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportedFile_Format",
                table: "ImportedFiles",
                sql: "\"Format\" IN (1, 2)");
        }
    }
}
