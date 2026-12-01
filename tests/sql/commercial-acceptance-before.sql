CREATE SCHEMA pricing;
CREATE TABLE pricing."RateHeaders" (
    id uuid PRIMARY KEY, quo_number text, status text NOT NULL,
    is_deleted boolean NOT NULL DEFAULT false,
    pending_reapproval boolean NOT NULL DEFAULT false,
    accepted_at_utc timestamptz, rate_type text NOT NULL DEFAULT 'Spot',
    client_name text DEFAULT 'Client', total_sale_amount numeric NOT NULL DEFAULT 100
);
CREATE TABLE pricing.outbox_messages (event_name text NOT NULL, payload_json jsonb NOT NULL);
INSERT INTO pricing."RateHeaders" (id, quo_number, status, accepted_at_utc, is_deleted) VALUES
('00000000-0000-0000-0000-000000000001','Q1','Open',NULL,false),
('00000000-0000-0000-0000-000000000002','Q2','Expired',NULL,false),
('00000000-0000-0000-0000-000000000003','Q3','Sent','2020-11-20T12:00:00Z',false),
('00000000-0000-0000-0000-000000000004','Q4','Cancelled',NULL,false),
('00000000-0000-0000-0000-000000000005','Q5','Open',NULL,true),
('00000000-0000-0000-0000-000000000006','Q6','Open',NULL,false),
('00000000-0000-0000-0000-000000000007','Q7','AcceptedByClient','2020-09-01T12:00:00Z',false),
('00000000-0000-0000-0000-000000000008','Q8','QUOVinculada',NULL,false),
('00000000-0000-0000-0000-000000000009','Q9','Open',NULL,false),
('00000000-0000-0000-0000-000000000010','Q10','PendingApproval',NULL,false),
('00000000-0000-0000-0000-000000000011','Q11','Open',NULL,false);
INSERT INTO pricing.outbox_messages VALUES
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000001","acceptedAtUtc":"2020-10-20T06:00:00-06:00","occurredAt":"2020-11-20T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000001","acceptedAtUtc":"2020-11-20T12:00:00Z"}'),
('pricing.rate.accepted_by_client','{"rateId":"00000000-0000-0000-0000-000000000002","occurredAt":"2020-10-21T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000003","acceptedAtUtc":"2020-10-22T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000004","acceptedAtUtc":"2020-10-20T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000005","acceptedAtUtc":"2020-10-20T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000006","acceptedAtUtc":"not-a-date"}'),
('pricing.rate.accepted_by_client','{"rateId":"00000000-0000-0000-0000-000000000007","occurredAt":"2020-10-20T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000008","acceptedAtUtc":"2020-10-20T12:00:00Z"}'),
('pricing.quote.linked.v1','{"rateId":"00000000-0000-0000-0000-000000000009","acceptedAtUtc":"2020-10-20T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000010","acceptedAtUtc":"2020-10-24T12:00:00Z"}'),
('pricing.quote.accepted.v1','{"rateId":"00000000-0000-0000-0000-000000000011","acceptedAtUtc":null,"occurredAt":"2020-10-20T12:00:00Z"}');
