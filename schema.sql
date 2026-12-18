CREATE TABLE ledger_receipt (
    receipt_key text PRIMARY KEY,
    payload bytea NOT NULL,
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    line_count integer NOT NULL CHECK (line_count BETWEEN 1 AND 100),
    net_cents bigint NOT NULL
);

CREATE TABLE ledger_line (
    invoice_key text PRIMARY KEY CHECK (invoice_key ~ '^[0-9]{6}$'),
    receipt_key text NOT NULL REFERENCES ledger_receipt (receipt_key),
    label text NOT NULL,
    cents bigint NOT NULL CHECK (cents <> 0)
);

CREATE TABLE ledger_outbox (
    receipt_key text PRIMARY KEY REFERENCES ledger_receipt (receipt_key),
    event_name text NOT NULL CHECK (event_name = 'receipt.accepted')
);
