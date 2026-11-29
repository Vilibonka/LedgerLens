using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerLens.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SecureIngestionM3 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BuyerKey",
                table: "Invoices",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "BankTransactions",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ImportedFiles",
                columns: table => new
                {
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Format = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Inserted = table.Column<int>(type: "integer", nullable: false),
                    Duplicates = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportedFiles", x => x.ImportBatchId);
                    table.CheckConstraint("CK_ImportedFile_Format", "\"Format\" IN (1, 2)");
                    table.CheckConstraint("CK_ImportedFile_Size", "octet_length(\"Content\") BETWEEN 1 AND 5242880");
                    table.ForeignKey(
                        name: "FK_ImportedFiles_ImportBatches_ImportBatchId",
                        column: x => x.ImportBatchId,
                        principalTable: "ImportBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportPreviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Format = table.Column<int>(type: "integer", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Inserted = table.Column<int>(type: "integer", nullable: false),
                    Duplicates = table.Column<int>(type: "integer", nullable: false),
                    IdenticalFile = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportPreviews", x => x.Id);
                    table.CheckConstraint("CK_Preview_Format", "\"Format\" IN (1, 2)");
                    table.CheckConstraint("CK_Preview_Payload", "(\"BatchId\" IS NULL AND octet_length(\"Content\") BETWEEN 1 AND 5242880 AND \"Content\" IS NOT NULL) OR (\"BatchId\" IS NOT NULL AND \"Content\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_ImportPreviews_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportPreviews_ImportBatches_OrganizationId_BatchId_Source",
                        columns: x => new { x.OrganizationId, x.BatchId, x.Source },
                        principalTable: "ImportBatches",
                        principalColumns: new[] { "OrganizationId", "Id", "Source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportPreviews_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ImportPreviews_ExpiresAt",
                table: "ImportPreviews",
                column: "ExpiresAt",
                filter: "\"BatchId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ImportPreviews_OrganizationId_BatchId_Source",
                table: "ImportPreviews",
                columns: new[] { "OrganizationId", "BatchId", "Source" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportPreviews_OrganizationId_OwnerId_ExpiresAt",
                table: "ImportPreviews",
                columns: new[] { "OrganizationId", "OwnerId", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportPreviews_OwnerId",
                table: "ImportPreviews",
                column: "OwnerId");

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE, DELETE ON "ImportPreviews" TO ledgerlens_runtime;
                GRANT SELECT, INSERT ON "ImportedFiles" TO ledgerlens_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ImportedFiles");

            migrationBuilder.DropTable(
                name: "ImportPreviews");

            migrationBuilder.DropColumn(
                name: "BuyerKey",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "BankTransactions");
        }
    }
}
