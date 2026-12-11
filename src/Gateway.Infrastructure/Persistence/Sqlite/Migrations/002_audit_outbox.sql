CREATE TABLE IF NOT EXISTS audit_log (
    id TEXT NOT NULL PRIMARY KEY,
    occurred_at TEXT NOT NULL,
    client_id TEXT NOT NULL,
    person_id TEXT NULL,
    endpoint TEXT NOT NULL,
    method TEXT NOT NULL,
    outcome TEXT NOT NULL,
    status_code INTEGER NOT NULL,
    correlation_id TEXT NOT NULL,
    stale_age_seconds INTEGER NULL,
    created_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_audit_log_occurred_at ON audit_log (occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_log_client ON audit_log (client_id);
CREATE INDEX IF NOT EXISTS ix_audit_log_correlation ON audit_log (correlation_id);

CREATE TRIGGER IF NOT EXISTS audit_log_no_update
BEFORE UPDATE ON audit_log
BEGIN
    SELECT RAISE(ABORT, 'audit_log is append-only');
END;

CREATE TRIGGER IF NOT EXISTS audit_log_no_delete
BEFORE DELETE ON audit_log
BEGIN
    SELECT RAISE(ABORT, 'audit_log is append-only');
END;

CREATE TABLE IF NOT EXISTS outbox_messages (
    id TEXT NOT NULL PRIMARY KEY,
    event_type TEXT NOT NULL,
    payload TEXT NOT NULL,
    correlation_id TEXT NOT NULL,
    created_at TEXT NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    sent_at TEXT NULL,
    next_attempt_at TEXT NULL,
    last_error TEXT NULL
);

CREATE INDEX IF NOT EXISTS ix_outbox_pending
    ON outbox_messages (created_at)
    WHERE sent_at IS NULL;

CREATE TABLE IF NOT EXISTS correction_requests (
    id TEXT NOT NULL PRIMARY KEY,
    consumer_person_id TEXT NOT NULL,
    client_id TEXT NOT NULL,
    reason TEXT NOT NULL,
    correlation_id TEXT NOT NULL,
    created_at TEXT NOT NULL,
    status TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_correction_requests_person
    ON correction_requests (consumer_person_id);

CREATE TABLE IF NOT EXISTS idempotency_keys (
    client_id TEXT NOT NULL,
    endpoint TEXT NOT NULL,
    consumer_person_id TEXT NOT NULL,
    key TEXT NOT NULL,
    request_hash TEXT NOT NULL,
    status_code INTEGER NOT NULL,
    response_body TEXT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    PRIMARY KEY (client_id, endpoint, consumer_person_id, key)
);

CREATE INDEX IF NOT EXISTS ix_idempotency_expiry ON idempotency_keys (expires_at);
