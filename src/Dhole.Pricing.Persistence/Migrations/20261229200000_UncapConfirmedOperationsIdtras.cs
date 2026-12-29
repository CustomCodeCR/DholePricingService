using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261229200000_UncapConfirmedOperationsIdtras")]
public sealed class UncapConfirmedOperationsIdtras : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders" ALTER COLUMN confirmed_operations_idtras TYPE text;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Keep confirmed relationships even if they exceed the former column size.
    }
}
