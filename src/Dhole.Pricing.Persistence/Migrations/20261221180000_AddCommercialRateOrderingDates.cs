using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261221180000_AddCommercialRateOrderingDates")]
public sealed class AddCommercialRateOrderingDates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders"
            ADD COLUMN commercial_status_changed_at_utc timestamptz,
            ADD COLUMN sent_at_utc timestamptz,
            ADD COLUMN reapproval_requested_at_utc timestamptz;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders"
            DROP COLUMN commercial_status_changed_at_utc,
            DROP COLUMN sent_at_utc,
            DROP COLUMN reapproval_requested_at_utc;
        """);
}
