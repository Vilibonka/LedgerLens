using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LedgerLens.Infrastructure.Persistence.Migrations;

[DbContext(typeof(LedgerLensDbContext))]
[Migration("20261130202000_AuthenticatorTokenPermissions")]
public sealed class AuthenticatorTokenPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        GRANT SELECT, INSERT, UPDATE, DELETE ON "AspNetUserTokens" TO ledgerlens_runtime;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        REVOKE SELECT, INSERT, UPDATE, DELETE ON "AspNetUserTokens" FROM ledgerlens_runtime;
        """);
}
