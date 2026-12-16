using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261130080000_AddOperationsReviewEvidence")]
public sealed class AddOperationsReviewEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pricing.pricing_operations_review_requests ADD COLUMN IF NOT EXISTS evidence_json text NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pricing.pricing_operations_review_requests DROP COLUMN IF EXISTS evidence_json;");
}
