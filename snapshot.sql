SELECT jsonb_build_object(
  'receipts', (SELECT COALESCE(jsonb_agg(jsonb_build_object(
    'receipt_key', receipt_key, 'payload_hex', encode(payload, 'hex'), 'sha256', sha256,
    'line_count', line_count, 'net_cents', net_cents
  ) ORDER BY receipt_key), '[]'::jsonb) FROM ledger_receipt),
  'lines', (SELECT COALESCE(jsonb_agg(to_jsonb(l) ORDER BY invoice_key), '[]'::jsonb) FROM ledger_line AS l),
  'outbox', (SELECT COALESCE(jsonb_agg(to_jsonb(e) ORDER BY receipt_key), '[]'::jsonb) FROM ledger_outbox AS e)
);
