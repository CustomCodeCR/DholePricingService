DO $test$
BEGIN
    IF (SELECT count(*) FROM pricing."CommercialAcceptanceContinuityAudit") <> 4
       OR (SELECT count(*) FROM pricing."RateHeaders" WHERE accepted_at_utc IS NOT NULL) <> 5
       OR (SELECT accepted_at_utc FROM pricing."RateHeaders" WHERE quo_number='Q1') IS DISTINCT FROM '2020-10-20T12:00:00Z'::timestamptz
       OR (SELECT accepted_at_utc FROM pricing."RateHeaders" WHERE quo_number='Q3') IS DISTINCT FROM '2020-10-22T12:00:00Z'::timestamptz
       OR (SELECT accepted_at_utc FROM pricing."RateHeaders" WHERE quo_number='Q7') IS DISTINCT FROM '2020-09-01T12:00:00Z'::timestamptz
       OR (SELECT total_sale_amount FROM pricing."RateHeaders" WHERE quo_number='Q1') <> 100
    THEN RAISE EXCEPTION 'Historical reconciliation failed'; END IF;
    UPDATE pricing."RateHeaders" SET accepted_at_utc=NULL, status='Sent' WHERE quo_number='Q1';
    UPDATE pricing."RateHeaders" SET accepted_at_utc='2020-12-01T12:00:00Z' WHERE quo_number='Q1';
    IF (SELECT accepted_at_utc FROM pricing."RateHeaders" WHERE quo_number='Q1') IS DISTINCT FROM '2020-10-20T12:00:00Z'::timestamptz
    THEN RAISE EXCEPTION 'Acceptance date disappeared'; END IF;
    BEGIN
        UPDATE pricing."RateHeaders" SET is_deleted=true WHERE quo_number='Q1';
        RAISE EXCEPTION 'Accepted sale was deleted';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
    UPDATE pricing."RateHeaders" SET status='Cancelled' WHERE quo_number='Q1';
    IF (SELECT accepted_at_utc FROM pricing."RateHeaders" WHERE quo_number='Q1') IS DISTINCT FROM '2020-10-20T12:00:00Z'::timestamptz
    THEN RAISE EXCEPTION 'Withdrawal erased acceptance history'; END IF;
END;
$test$;
