using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261202213000_AddOperationsPreparedRevision")]
public sealed class AddOperationsPreparedRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pricing.pricing_operations_review_requests ADD COLUMN IF NOT EXISTS prepared_revision_number integer NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Commercial approval history must be retained.");
}
