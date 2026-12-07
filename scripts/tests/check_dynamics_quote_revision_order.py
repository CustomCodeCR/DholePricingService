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
