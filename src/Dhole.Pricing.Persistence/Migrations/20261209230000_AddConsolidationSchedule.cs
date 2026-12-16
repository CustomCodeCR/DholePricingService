using CustomCodeFramework.Messaging.Outbox;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261209230000_AddConsolidationSchedule")]
public sealed class AddConsolidationSchedule : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        var pending = OutboxMessageStatus.Pending.ToString();
        migrationBuilder.Sql($$"""
            ALTER TABLE pricing."OwnLclConsolidations"
              ADD COLUMN schedule_cutoff date,
              ADD COLUMN schedule_version bigint NOT NULL DEFAULT 1;
            ALTER TABLE pricing."OwnLclConsolidations"
              ADD CONSTRAINT own_lcl_schedule_cutoff_before_etd
                CHECK (schedule_cutoff IS NULL OR etd IS NULL OR schedule_cutoff <= etd);
            CREATE FUNCTION pricing.own_lcl_schedule_revision() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
              IF TG_OP = 'UPDATE' THEN
                IF ROW(NEW.name, NEW.pol_name, NEW.pol_code, NEW.panama_arrival_port_name,
                       NEW.panama_arrival_port_code, NEW.pod_name, NEW.pod_code, NEW.schedule_cutoff, NEW.etd, NEW.is_active)
                   IS DISTINCT FROM
                   ROW(OLD.name, OLD.pol_name, OLD.pol_code, OLD.panama_arrival_port_name,
                       OLD.panama_arrival_port_code, OLD.pod_name, OLD.pod_code, OLD.schedule_cutoff, OLD.etd, OLD.is_active)
                THEN NEW.schedule_version := OLD.schedule_version + 1;
                ELSE NEW.schedule_version := OLD.schedule_version;
                END IF;
              END IF;
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER own_lcl_schedule_revision BEFORE UPDATE ON pricing."OwnLclConsolidations"
                FOR EACH ROW EXECUTE FUNCTION pricing.own_lcl_schedule_revision();

            CREATE FUNCTION pricing.own_lcl_schedule_outbox() RETURNS trigger LANGUAGE plpgsql AS $fn$
            DECLARE event_id uuid := gen_random_uuid();
            BEGIN
              IF NEW.id = '4d49414d-4900-4000-8000-000000000001'::uuid THEN RETURN NEW; END IF;
              IF TG_OP = 'UPDATE' AND NEW.schedule_version = OLD.schedule_version THEN RETURN NEW; END IF;
              INSERT INTO pricing.outbox_messages
                (id,event_id,event_type,event_name,source_service,payload_json,correlation_id,status,retry_count,created_at)
              VALUES (event_id,event_id,'pricing.consolidation-schedule.changed.v1','pricing.consolidation-schedule.changed.v1',
                'DholePricingService',jsonb_build_object('consolidationId',NEW.id,'name',NEW.name,'modality','LCL',
                'origin',coalesce(nullif(NEW.pol_name,''),NEW.pol_code),
                'destination',coalesce(nullif(NEW.panama_arrival_port_name,''),nullif(NEW.panama_arrival_port_code,''),nullif(NEW.pod_name,''),NEW.pod_code),
                'cutoff',NEW.schedule_cutoff,'etd',NEW.etd,'version',NEW.schedule_version,'active',NEW.is_active),
                NEW.id::text,'{{pending}}',0,now());
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER own_lcl_schedule_outbox AFTER INSERT OR UPDATE ON pricing."OwnLclConsolidations"
                FOR EACH ROW EXECUTE FUNCTION pricing.own_lcl_schedule_outbox();

            INSERT INTO pricing.outbox_messages
              (id,event_id,event_type,event_name,source_service,payload_json,correlation_id,status,retry_count,created_at)
            SELECT e.id,e.id,'pricing.consolidation-schedule.changed.v1','pricing.consolidation-schedule.changed.v1',
              'DholePricingService',jsonb_build_object('consolidationId',c.id,'name',c.name,'modality','LCL',
              'origin',coalesce(nullif(c.pol_name,''),c.pol_code),
              'destination',coalesce(nullif(c.panama_arrival_port_name,''),nullif(c.panama_arrival_port_code,''),nullif(c.pod_name,''),c.pod_code),
              'cutoff',c.schedule_cutoff,'etd',c.etd,'version',c.schedule_version,'active',c.is_active),
              c.id::text,'{{pending}}',0,now()
            FROM pricing."OwnLclConsolidations" c CROSS JOIN LATERAL (SELECT gen_random_uuid() AS id WHERE c.id IS NOT NULL) e
            WHERE c.id <> '4d49414d-4900-4000-8000-000000000001'::uuid;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER IF EXISTS own_lcl_schedule_outbox ON pricing."OwnLclConsolidations";
        DROP TRIGGER IF EXISTS own_lcl_schedule_revision ON pricing."OwnLclConsolidations";
        DROP FUNCTION IF EXISTS pricing.own_lcl_schedule_outbox();
        DROP FUNCTION IF EXISTS pricing.own_lcl_schedule_revision();
        ALTER TABLE pricing."OwnLclConsolidations" DROP CONSTRAINT IF EXISTS own_lcl_schedule_cutoff_before_etd,
          DROP COLUMN schedule_cutoff, DROP COLUMN schedule_version;
        """);
}
