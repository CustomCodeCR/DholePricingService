using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261201000100_PreserveCommercialAcceptanceHistory")]
public sealed class PreserveCommercialAcceptanceHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The audited data repair and database guard share the EF transaction.
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pricing."CommercialAcceptanceContinuityAudit" (
                rate_id uuid PRIMARY KEY,
                quo_number text,
                previous_accepted_at_utc timestamptz,
                recovered_accepted_at_utc timestamptz NOT NULL,
                recovered_at_utc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            
            -- Both committed acceptance contracts carry the actual commercial date.
            -- Never use delivery time, link events or ordinary IDTRA assignment as evidence.
            WITH raw_events AS MATERIALIZED (
                SELECT lower(payload_json ->> 'rateId') AS rate_id_text,
                       CASE event_name
                           WHEN 'pricing.rate.accepted_by_client' THEN payload_json ->> 'occurredAt'
                           WHEN 'pricing.quote.accepted.v1' THEN payload_json ->> 'acceptedAtUtc'
                       END AS date_text
                FROM pricing.outbox_messages
                WHERE event_name IN ('pricing.rate.accepted_by_client', 'pricing.quote.accepted.v1')
            ), parsed AS MATERIALIZED (
                SELECT rate_id_text,
                       CASE WHEN date_text ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}[Tt][0-9]{2}:[0-9]{2}:[0-9]{2}([.][0-9]+)?([Zz]|[+-][0-9]{2}:[0-9]{2})$'
                                 AND pg_input_is_valid(date_text, 'timestamp with time zone')
                            THEN date_text::timestamptz END AS accepted_at
                FROM raw_events
            ), first_events AS (
                SELECT rate_id_text, min(accepted_at) AS accepted_at
                FROM parsed
                WHERE accepted_at IS NOT NULL AND accepted_at <= CURRENT_TIMESTAMP
                GROUP BY rate_id_text
            ), candidates AS MATERIALIZED (
                SELECT r.id, r.accepted_at_utc AS old_date, e.accepted_at AS actual_date
                FROM pricing."RateHeaders" r
                JOIN first_events e ON e.rate_id_text = r.id::text
                WHERE NOT r.is_deleted
                  AND r.status NOT IN ('Cancelled', 'RejectedByClient', 'Closed', 'QUOVinculada')
                  AND NOT (r.rate_type = 'Tariff' AND coalesce(r.client_name, '') ILIKE '%tarifario%')
                  AND (r.accepted_at_utc IS NULL OR e.accepted_at < r.accepted_at_utc)
                  AND NOT EXISTS (
                      SELECT 1 FROM pricing."CommercialAcceptanceContinuityAudit" a WHERE a.rate_id = r.id
                  )
            ), repaired AS (
                UPDATE pricing."RateHeaders" r
                SET accepted_at_utc = c.actual_date
                FROM candidates c
                WHERE r.id = c.id AND r.accepted_at_utc IS NOT DISTINCT FROM c.old_date
                  AND NOT r.is_deleted
                  AND r.status NOT IN ('Cancelled', 'RejectedByClient', 'Closed', 'QUOVinculada')
                RETURNING r.id, r.quo_number, c.old_date, r.accepted_at_utc
            )
            INSERT INTO pricing."CommercialAcceptanceContinuityAudit" (
                rate_id, quo_number, previous_accepted_at_utc, recovered_accepted_at_utc
            )
            SELECT id, quo_number, old_date, accepted_at_utc FROM repaired;
            
            -- Commercial acceptance is immutable after this audited repair. Even a stale
            -- generic update cannot clear or advance the first recorded acceptance.
            CREATE OR REPLACE FUNCTION pricing.preserve_commercial_acceptance_history()
            RETURNS trigger LANGUAGE plpgsql AS $guard$
            BEGIN
                IF OLD.accepted_at_utc IS NOT NULL THEN
                    NEW.accepted_at_utc := OLD.accepted_at_utc;
                END IF;
                IF NOT OLD.is_deleted AND NEW.is_deleted
                   AND OLD.status NOT IN ('Cancelled', 'RejectedByClient', 'Closed', 'QUOVinculada')
                   AND (OLD.accepted_at_utc IS NOT NULL OR OLD.pending_reapproval OR OLD.status = 'AcceptedByClient')
                THEN
                    RAISE EXCEPTION 'Accepted commercial quotations must be withdrawn through the authorized workflow, not deleted'
                        USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            
            DROP TRIGGER IF EXISTS preserve_commercial_acceptance_history ON pricing."RateHeaders";
            CREATE TRIGGER preserve_commercial_acceptance_history
            BEFORE UPDATE OF accepted_at_utc, is_deleted ON pricing."RateHeaders"
            FOR EACH ROW EXECUTE FUNCTION pricing.preserve_commercial_acceptance_history();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A rollback must not silently remove commercial acceptance protection
        // or erase recovered historical dates.
        throw new System.NotSupportedException("Commercial acceptance continuity requires a reviewed corrective migration.");
    }
}
