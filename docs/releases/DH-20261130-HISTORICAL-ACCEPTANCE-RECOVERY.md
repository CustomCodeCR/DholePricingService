# Historical acceptance date recovery

Release DH-20261130-HISTORICAL-ACCEPTANCE-RECOVERY. PostgreSQL 16 required. Startup uses the existing EF migration coordinator. Migration runs once in an EF transaction; subsequent runs are safe. Stop/restrict concurrent commercial writes during rehearsal and deployment; back up pricing before application. No acceptance notification, new sale, or revised quote is generated. The audit table is a SQL-managed operational ledger, not an EF domain entity.

Eligibility: not deleted, AcceptedByClient, null accepted_at_utc, syntactically valid IDTRA (single or comma-delimited), not a tariff master, no overlapping IDTRA with another accepted non-deleted row. Earliest valid acceptance outbox event wins. Otherwise use original updated_at_utc only if non-null, not before creation and not in future. A date sourced from modification is an estimate, not historical proof. Existing timestamps are never changed. An invalid date or duplicate IDTRA is left for manual review.

Read-only evidence after migration:

```sql
SELECT recovery_source,
       date_trunc('month', recovered_accepted_at_utc AT TIME ZONE 'America/Costa_Rica') AS commercial_month,
       count(*) AS recovered
FROM pricing."HistoricalAcceptanceRecoveryAudit"
GROUP BY 1,2 ORDER BY 2,1;

SELECT rate_id, quo_number, idtra_number, recovery_source,
       original_updated_at_utc, recovered_accepted_at_utc
FROM pricing."HistoricalAcceptanceRecoveryAudit"
ORDER BY recovered_accepted_at_utc, quo_number;

SELECT quo_number, idtra_number, updated_at_utc
FROM pricing."RateHeaders"
WHERE status = 'AcceptedByClient' AND NOT is_deleted AND accepted_at_utc IS NULL
ORDER BY quo_number;
```

Staging acceptance gate: compare counts and amounts by currency before/after; check events vs fallback, duplicates, invalid IDTRAs, deleted/closed/rejected rows, existing dates, month boundaries in Costa Rica; repeat without further writes; verify dashboard/report/Excel and existing realtime refresh/reconnect. Do not replay acceptance events; existing clients refresh the report after deployment. Restore database backup if rehearsal fails. Automatic down is intentionally disabled; review each audit row and subsequent revisions before any manual reversal. Production only after staging evidence and authorization.
