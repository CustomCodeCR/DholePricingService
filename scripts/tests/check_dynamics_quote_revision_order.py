#!/usr/bin/env python3
"""Exercise the actual delivery SQL against an isolated PostgreSQL CI service."""
import re
import subprocess
from pathlib import Path

worker = Path("src/Dhole.Pricing.Api/Services/DynamicsQuoteDeliveryWorker.cs").read_text()
queries = re.findall(r'"""([\s\S]*?)"""', worker)
quarantine = next(q.strip() for q in queries if 'AS stale' in q)
claim = next(q.strip() for q in queries if 'AS candidate' in q and 'RETURNING "Id"' in q)
def sql(s):
    return subprocess.check_output(["psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1"], input=s, text=True).strip()

setup = '''
BEGIN;
CREATE SCHEMA pricing;
CREATE TABLE pricing."DynamicsQuoteSyncJobs" (
"Id" text PRIMARY KEY, "RateId" text, "RevisionNumber" integer, "Status" text,
"Attempts" integer DEFAULT 0, "RecoveryAttempt" integer DEFAULT 0,
"LastError" text, "ResponseJson" text,
"LeaseExpiresAtUtc" timestamptz, "NextAttemptAtUtc" timestamptz DEFAULT now(),
"CreatedAtUtc" timestamptz DEFAULT now());
'''
def case(rows, expected, pre="", post=""):
    values = ", ".join(rows)
    result = sql(setup + '''
INSERT INTO pricing."DynamicsQuoteSyncJobs"
("Id","RateId","RevisionNumber","Status","Attempts","NextAttemptAtUtc","CreatedAtUtc","ResponseJson")
VALUES ''' + values + ";\n" + pre + "\n" + quarantine + ";\n" + claim + ";\n" + post + "\nROLLBACK;")
    assert result.splitlines() == expected, (result, expected)

row = lambda id, rate, rev, status, attempts, delay, evidence="original": (
    f"('{id}','{rate}',{rev},'{status}',{attempts},now()+interval '{delay}',now(),'{evidence}')"
)
case([row("old","A",1,"Retry",1,"1 hour"), row("new","A",2,"Pending",0,"0 seconds"),
      row("other","B",1,"Pending",0,"0 seconds")], ["other"])
case([row("old","A",1,"Pending",0,"0 seconds"), row("new","A",2,"Pending",0,"0 seconds")], ["old"])
case([row("old","A",1,"Retry",1,"0 seconds"), row("new","A",2,"Completed",1,"0 seconds")],
     ["NeedsAttention|original"], post='SELECT "Status" || \'|\' || "ResponseJson" FROM pricing."DynamicsQuoteSyncJobs" WHERE "Id"=\'old\';')
case([row("old","A",1,"Completed",1,"0 seconds"), row("new","A",2,"Pending",0,"0 seconds")], ["new"])
case([row("old","A",1,"NeedsAttention",1,"0 seconds"), row("new","A",2,"Pending",0,"0 seconds")], ["new"])
case([row("old","A",1,"Processing",1,"0 seconds"), row("new","A",2,"Pending",0,"0 seconds")], [],
     pre='UPDATE pricing."DynamicsQuoteSyncJobs" SET "LeaseExpiresAtUtc"=now()+interval \'1 minute\' WHERE "Id"=\'old\';')
print("PASS Dynamics revision ordering and preservation of historical evidence")

# Exercise the actual authorization recovery SQL, not a reimplementation.
recovery = next(q.strip() for q in queries if '"RecoveryAttempt" = 0' in q and 'IS JSON OBJECT' in q)
good = '{"stage":"schema","postAttempted":false,"httpStatus":401,"providerCode":"integration_key_invalid"}'
posted = good.replace('false', 'true')
currency = good.replace('schema', 'currency').replace('integration_key_invalid', 'crud_key_invalid')
rows = [
    row("safe", "A", 1, "NeedsAttention", 1, "1 hour", good),
    row("posted", "B", 1, "NeedsAttention", 1, "1 hour", posted),
    row("bad-json", "C", 1, "NeedsAttention", 1, "1 hour", "invalid"),
    row("old", "D", 1, "NeedsAttention", 1, "1 hour", good),
    row("new", "D", 2, "Pending", 0, "0 seconds"),
    row("exhausted", "E", 1, "NeedsAttention", 10, "1 hour", good),
    row("no-idtra", "F", 1, "NeedsAttention", 1, "1 hour", good),
    row("currency", "G", 1, "NeedsAttention", 2, "1 hour", currency),
    row("generation", "H", 1, "NeedsAttention", 1, "1 hour", good),
    row("complete", "I", 1, "Completed", 1, "1 hour", good),
]
result = sql(setup + '''
CREATE TABLE pricing."RateHeaders" (id text, revision_number integer, status text, is_deleted boolean, confirmed_operations_idtras text);
INSERT INTO pricing."RateHeaders" VALUES
('A',1,'AcceptedByClient',false,'IDTRA1'), ('B',1,'AcceptedByClient',false,'IDTRA2'),
('C',1,'AcceptedByClient',false,'IDTRA3'), ('D',2,'AcceptedByClient',false,'IDTRA4'),
('E',1,'AcceptedByClient',false,'IDTRA5'), ('F',1,'AcceptedByClient',false,NULL),
('G',1,'AcceptedByClient',false,'IDTRA7'), ('H',1,'AcceptedByClient',false,'IDTRA8'),
('I',1,'AcceptedByClient',false,'IDTRA9');
INSERT INTO pricing."DynamicsQuoteSyncJobs"
("Id","RateId","RevisionNumber","Status","Attempts","NextAttemptAtUtc","CreatedAtUtc","ResponseJson")
VALUES ''' + ", ".join(rows) + '''
;
UPDATE pricing."DynamicsQuoteSyncJobs" SET "RecoveryAttempt"=1 WHERE "Id"='generation';
''' + recovery + ";\n" + '''
SELECT "Id", "Status", "Attempts", "RecoveryAttempt"
FROM pricing."DynamicsQuoteSyncJobs" ORDER BY "Id";
ROLLBACK;
''')
assert result.splitlines() == [
    "bad-json|NeedsAttention|1|0", "complete|Completed|1|0", "currency|Retry|2|0",
    "exhausted|NeedsAttention|10|0", "generation|NeedsAttention|1|1",
    "new|Pending|0|0", "no-idtra|NeedsAttention|1|0", "old|NeedsAttention|1|0",
    "posted|NeedsAttention|1|0", "safe|Retry|1|0",
], result
print("PASS Dynamics pre-write authorization recovery and original identity preservation")
