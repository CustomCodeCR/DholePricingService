using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261201000200_AddOperationsReviewWorkLease")]
public sealed class AddOperationsReviewWorkLease : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing.pricing_operations_review_requests
            ADD COLUMN IF NOT EXISTS locked_by_user_id uuid NULL,
            ADD COLUMN IF NOT EXISTS locked_by_name varchar(200) NULL,
            ADD COLUMN IF NOT EXISTS lock_token uuid NULL,
            ADD COLUMN IF NOT EXISTS lock_expires_at_utc timestamptz NULL,
            ADD COLUMN IF NOT EXISTS work_status varchar(32) NULL,
            ADD COLUMN IF NOT EXISTS work_version bigint NOT NULL DEFAULT 0;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
