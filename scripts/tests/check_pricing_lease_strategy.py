#!/usr/bin/env python3
"""Structural guard: retry strategy must enclose each lease transaction."""
from pathlib import Path
import re

source = Path("src/Dhole.Pricing.Api/Endpoints/RateRequestLeaseEndpoints.cs").read_text(encoding="utf-8")
for name in ("ClaimCoreAsync", "HeartbeatAsync", "ReleaseOwnAsync"):
    match = re.search(r"private static async Task<IResult> " + name + r"\(", source)
    assert match, f"Missing {name}"
    following = source.find("\n    private static ", match.end())
    body = source[match.start():following if following != -1 else None]
    strategy = body.find("ExecuteLeaseTransactionAsync(db, async () =>")
    transaction = body.find("BeginTransactionAsync(ct)")
    assert 0 <= strategy < transaction, f"Transaction outside retry strategy: {name}"
    assert body.count("BeginTransactionAsync(ct)") == 1, f"Unexpected transaction count in {name}"
assert "db.Database.CreateExecutionStrategy().ExecuteAsync(operation)" in source
print("PASS: Claim, Heartbeat and ReleaseOwn use EF Core's Npgsql retry strategy.")


approval = Path("src/Dhole.Pricing.Api/Endpoints/ExpiredRateUpdateApprovalEndpoints.cs").read_text(encoding="utf-8")
for name in ("RequestAsync", "DecideAsync"):
    match = re.search(r"private static async Task<IResult> " + name + r"\(", approval)
    assert match, f"Missing {name}"
    following = approval.find("\n    private static ", match.end())
    body = approval[match.start():following if following != -1 else None]
    strategy = body.find("ExecuteApprovalTransactionAsync(db, async isRetry =>")
    transaction = body.find("BeginTransactionAsync(ct)")
    assert 0 <= strategy < transaction, f"Approval transaction outside retry strategy: {name}"
    assert body.count("BeginTransactionAsync(ct)") == 1
    assert "if (isRetry)" in body, f"Missing ambiguous-commit reconciliation: {name}"
    assert body.index("await db.SaveChangesAsync(ct)") < body.index("await transaction.CommitAsync(ct)")
assert "db.Database.CreateExecutionStrategy().ExecuteAsync" in approval
assert "if (isRetry) db.ChangeTracker.Clear();" in approval
print("PASS: expiry request/decision transactions use EF retry strategy and commit outbox atomically.")

# Regression: editing an existing seller modification must enter the provider
# execution strategy before beginning its explicit transaction.
seller = Path("src/Dhole.Pricing.Api/Endpoints/SellerRateRequestEndpoints.cs").read_text(encoding="utf-8")
start = seller.index("private static async Task<IResult> UpdateMineAsync(")
end = seller.index("private sealed record UpdateSellerRateRequest", start)
edit = seller[start:end]
assert edit.count("BeginTransactionAsync(cancellationToken)") == 1
assert "async Task<IResult> PersistAsync(bool isRetry)" in edit
assert "if (!isModification) return await PersistAsync(false);" in edit
assert re.search(r"CreateExecutionStrategy\(\)\.ExecuteAsync\(\s*\(\) => PersistAsync\(attempt\+\+ > 0\)\)", edit)
assert edit.index("db.ChangeTracker.Clear()") < edit.index("if (alreadyCommitted) return Results.Ok(entity.Id)") < edit.index("BeginTransactionAsync(cancellationToken)")
assert "x.PayloadJson == previousPayload" in edit and "rate.RevisionNumber == sourceRevisionNumber" in edit
assert "x.LockExpiresAtUtc == null || x.LockExpiresAtUtc <= now" in edit
assert edit.index("BeginTransactionAsync(cancellationToken)") < edit.index("ExecuteUpdateAsync(") < edit.index("QueuePricingRealtimeNotificationAsync(") < edit.index("await db.SaveChangesAsync(cancellationToken)") < edit.index("await transaction.CommitAsync(cancellationToken)")
print("PASS: Seller modification uses retry-compatible transaction, original CAS and atomic Outbox.")

# Rejected compare-and-swap edits must not stay tracked for the endpoint
# audit's later SaveChanges. Notification failure must roll back the edit.
assert edit.index("db.Entry(entity).State = EntityState.Detached;") < edit.index("ExecuteUpdateAsync(")
assert "RateModificationRequestPayload.ReadOriginalSellerContext(json)" in edit
assert "RateModificationRequestPayload.HasApprovedExpiryRenewal(modification)" in edit
assert "Pricing.ExpiredUpdateApprovalRequired" not in edit
assert "Pricing.RateRequestNotificationUnavailable" in edit
assert "StatusCodes.Status503ServiceUnavailable" in edit
assert "logger.LogError(exception" in edit and "TraceId={TraceId}" in edit
print("PASS: seller edits preserve renewal approval, reject stale writes and expose actionable dependency errors.")

# The edit endpoint must not re-authorize an existing request. Creation still
# enforces expiry approval and the generic creation endpoint rejects modifications.
assert "ExpiredRateUpdateApprovalPolicy." not in edit
assert 'modification["expiryRenewal"] =' not in edit
assert "RateModificationRequestPayload.HasApprovedExpiryRenewal(modification)" in edit
assert "sourceRevisionNumber != rate.RevisionNumber" in edit
assert "x.SellerUserId == currentUserId.Value" in edit
assert seller[:start].count("ExpiredRateUpdateApprovalPolicy.RequiresApproval(rate, DateTimeOffset.UtcNow)") >= 2
assert seller[:start].count("ExpiredRateUpdateApprovalPolicy.IsApprovedAsync(") >= 2
general = Path("src/Dhole.Pricing.Api/Endpoints/RateRequestEndpoints.cs").read_text(encoding="utf-8")
assert "if (RateModificationRequestPayload.IsModification(payloadJson))" in general
print("PASS: existing seller edits cannot reauthorize or bypass new-request approval; ownership and revision checks remain.")
