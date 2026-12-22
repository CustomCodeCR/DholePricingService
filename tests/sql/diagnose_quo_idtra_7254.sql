-- Execute with an authorized read-only role against Pricing. No data mutations.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '15s';
SELECT id, quo_number, status, client_account_id, idtra_number, operational_idtra_override,
       operational_idtra_case_id, operational_idtra_number, confirmed_operations_idtras, operations_binding_version
FROM pricing."RateHeaders"
WHERE quo_number = 'QUO-00000-001011'
   OR concat_ws(',', idtra_number, operational_idtra_number, confirmed_operations_idtras)
      ~ '(^|[^0-9])(13044|13114|13112)($|[^0-9])'
ORDER BY quo_number, id;
ROLLBACK;
