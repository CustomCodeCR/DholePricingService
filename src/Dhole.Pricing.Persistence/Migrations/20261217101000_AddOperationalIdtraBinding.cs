using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261217101000_AddOperationalIdtraBinding")]
public sealed class AddOperationalIdtraBinding : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders"
          ADD COLUMN operational_idtra_override boolean NOT NULL DEFAULT false,
          ADD COLUMN operational_idtra_case_id uuid,
          ADD COLUMN operational_idtra_number varchar(100),
          ADD CONSTRAINT ck_rate_operational_idtra_pair
            CHECK ((operational_idtra_case_id IS NULL) = (operational_idtra_number IS NULL));
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE pricing."RateHeaders" DROP CONSTRAINT ck_rate_operational_idtra_pair,
          DROP COLUMN operational_idtra_override,
          DROP COLUMN operational_idtra_case_id,
          DROP COLUMN operational_idtra_number;
        """);
}
