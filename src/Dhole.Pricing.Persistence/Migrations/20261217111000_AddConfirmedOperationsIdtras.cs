using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261217111000_AddConfirmedOperationsIdtras")]
public sealed class AddConfirmedOperationsIdtras : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders"
            ADD COLUMN operations_binding_version bigint NOT NULL DEFAULT 0,
            ADD COLUMN confirmed_operations_idtras varchar(2000);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders"
            DROP COLUMN confirmed_operations_idtras,
            DROP COLUMN operations_binding_version;
        """);
}
