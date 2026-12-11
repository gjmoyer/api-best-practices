CREATE TABLE IF NOT EXISTS person_id_map (
    consumer_person_id TEXT NOT NULL PRIMARY KEY,
    upstream_person_id TEXT NOT NULL UNIQUE
);

CREATE TABLE IF NOT EXISTS client_entitlements (
    client_id TEXT NOT NULL,
    consumer_person_id TEXT NOT NULL,
    PRIMARY KEY (client_id, consumer_person_id),
    FOREIGN KEY (consumer_person_id) REFERENCES person_id_map (consumer_person_id)
);

CREATE INDEX IF NOT EXISTS ix_client_entitlements_client
    ON client_entitlements (client_id);
