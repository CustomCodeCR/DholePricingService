using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dhole.Pricing.Persistence.Migrations;

[DbContext(typeof(ServiceDbContext))]
[Migration("20261130235900_RecoverHistoricalAcceptedAtUtc")]
public sealed class RecoverHistoricalAcceptedAtUtc : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // PostgreSQL 16; one transaction with the EF migration history entry.
        // Only historical accepted quotes, never price/status/IDTRA changes.
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pricing."HistoricalAcceptanceRecoveryAudit" (
                rate_id uuid PRIMARY KEY,
                quo_number text,
                idtra_number text NOT NULL,
                original_updated_at_utc timestamptz,
                recovered_accepted_at_utc timestamptz NOT NULL,
                recovery_source text NOT NULL CHECK (recovery_source IN ('outbox_acceptance', 'historical_updated_at')),
                recovered_at_utc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            
            WITH eligible AS MATERIALIZED (
                SELECT r.id, r.quo_number, r.idtra_number, r.created_at_utc, r.updated_at_utc
                FROM pricing."RateHeaders" r
                WHERE r.status = 'AcceptedByClient'
                  AND NOT r.is_deleted
                  AND r.accepted_at_utc IS NULL
                  AND r.idtra_number IS NOT NULL
                  AND upper(btrim(r.idtra_number)) ~ '^IDTRA[0-9]+([.][0-9]+)?([[:space:]]*,[[:space:]]*IDTRA[0-9]+([.][0-9]+)?)*$'
                  AND NOT (r.rate_type = 'Tariff' AND coalesce(r.client_name, '') ILIKE '%tarifario%')
                  AND NOT EXISTS (
                      SELECT 1
                      FROM pricing."RateHeaders" other
                      CROSS JOIN LATERAL regexp_split_to_table(upper(btrim(other.idtra_number)), '[[:space:]]*,[[:space:]]*') AS other_tokens(token)
                      WHERE other.id <> r.id AND NOT other.is_deleted
                        AND other.status = 'AcceptedByClient'
                        AND other_tokens.token IN (
                            SELECT token FROM regexp_split_to_table(upper(btrim(r.idtra_number)), '[[:space:]]*,[[:space:]]*') AS tokens(token)
                        )
                  )
            ), event_payloads AS MATERIALIZED (
                SELECT lower(payload_json ->> 'rateId') AS rate_id_text,
                       payload_json ->> 'occurredAt' AS occurred_at_text
                FROM pricing.outbox_messages
                WHERE event_name = 'pricing.rate.accepted_by_client'
            ), parsed_events AS MATERIALIZED (
                SELECT rate_id_text,
                    CASE WHEN occurred_at_text ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}[Tt][0-9]{2}:[0-9]{2}:[0-9]{2}([.][0-9]+)?([Zz]|[+-][0-9]{2}:[0-9]{2})$'
                              AND pg_input_is_valid(occurred_at_text, 'timestamp with time zone')
                         THEN occurred_at_text::timestamptz
                    END AS occurred_at
                FROM event_payloads
            ), first_acceptances AS (
                SELECT e.id, min(p.occurred_at) AS accepted_at
                FROM eligible e JOIN parsed_events p ON p.rate_id_text = e.id::text
                WHERE p.occurred_at <= CURRENT_TIMESTAMP
                GROUP BY e.id
            ), candidates AS (
                SELECT e.id,
                       e.updated_at_utc AS original_updated_at_utc,
                       coalesce(a.accepted_at, e.updated_at_utc) AS recovered_at,
                       CASE WHEN a.accepted_at IS NOT NULL THEN 'outbox_acceptance' ELSE 'historical_updated_at' END AS source
                FROM eligible e LEFT JOIN first_acceptances a ON a.id = e.id
                WHERE a.accepted_at IS NOT NULL OR
                      (e.updated_at_utc IS NOT NULL AND e.updated_at_utc >= e.created_at_utc AND e.updated_at_utc <= CURRENT_TIMESTAMP)
            ), repaired AS (
                UPDATE pricing."RateHeaders" r
                SET accepted_at_utc = c.recovered_at
                FROM candidates c
                WHERE r.id = c.id AND r.accepted_at_utc IS NULL AND NOT r.is_deleted
                  AND r.status = 'AcceptedByClient'
                  AND r.updated_at_utc IS NOT DISTINCT FROM c.original_updated_at_utc
                  AND NOT EXISTS (SELECT 1 FROM pricing."HistoricalAcceptanceRecoveryAudit" audit WHERE audit.rate_id = r.id)
                RETURNING r.id, r.quo_number, r.idtra_number, c.original_updated_at_utc,
                          r.accepted_at_utc, c.source
            )
            INSERT INTO pricing."HistoricalAcceptanceRecoveryAudit" (
                rate_id, quo_number, idtra_number, original_updated_at_utc, recovered_accepted_at_utc, recovery_source
            )
            SELECT id, quo_number, idtra_number, original_updated_at_utc, accepted_at_utc, source
            FROM repaired;
            
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Never clear commercial dates automatically: later changes may depend on them.
        // The immutable recovery ledger is retained for an individually reviewed repair.
        throw new System.NotSupportedException("Historical acceptance recovery is a data repair; use the audited recovery ledger for reviewed reversal.");
    }
}
