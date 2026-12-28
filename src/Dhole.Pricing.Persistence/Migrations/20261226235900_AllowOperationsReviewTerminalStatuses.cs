using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261226235900_AllowOperationsReviewTerminalStatuses")]
public sealed class AllowOperationsReviewTerminalStatuses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing.pricing_operations_review_requests
            DROP CONSTRAINT IF EXISTS ck_pricing_operations_review_status,
            ADD CONSTRAINT ck_pricing_operations_review_status CHECK (status IN
                ('PENDING_REVIEW','REVISION_REQUIRED','NO_PRICE_CHANGE_REQUIRED','RESOLVED_MODIFIED','REJECTED','SUPERSEDED'));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing.pricing_operations_review_requests
            DROP CONSTRAINT ck_pricing_operations_review_status,
            ADD CONSTRAINT ck_pricing_operations_review_status CHECK (status IN
                ('PENDING_REVIEW','REVISION_REQUIRED','NO_PRICE_CHANGE_REQUIRED','REJECTED')) NOT VALID;
        """);
}
