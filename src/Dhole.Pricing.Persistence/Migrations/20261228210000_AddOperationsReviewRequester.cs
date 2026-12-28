using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261228210000_AddOperationsReviewRequester")]
public sealed class AddOperationsReviewRequester : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing.pricing_operations_review_requests
            ADD COLUMN submitted_by uuid,
            ADD COLUMN submitted_by_name text,
            ADD COLUMN submitted_by_team text,
            ADD COLUMN submitted_at_utc timestamptz;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing.pricing_operations_review_requests
            DROP COLUMN submitted_by, DROP COLUMN submitted_by_name,
            DROP COLUMN submitted_by_team, DROP COLUMN submitted_at_utc;
        """);
}
