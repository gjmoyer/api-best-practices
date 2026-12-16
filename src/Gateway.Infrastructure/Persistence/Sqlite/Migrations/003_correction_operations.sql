-- Keep retries working across upgrades. If different URL spellings already
-- created multiple corrections, replay the most recent one. Preserve the
-- other historical rows and the original paths in the audit log.
WITH legacy AS (
    SELECT rowid AS id,
           lower(substr(endpoint, 1, 4)) AS version,
           row_number() OVER (
               PARTITION BY client_id, lower(substr(endpoint, 1, 4)), consumer_person_id, key
               ORDER BY expires_at DESC, rowid DESC
           ) AS priority
    FROM idempotency_keys
    WHERE lower(substr(endpoint, 1, 4)) IN ('/v1/', '/v2/')
)
UPDATE idempotency_keys
SET endpoint = CASE legacy.version
    WHEN '/v1/' THEN 'CreateCorrectionV1'
    WHEN '/v2/' THEN 'CreateCorrectionV2'
END
FROM legacy
WHERE idempotency_keys.rowid = legacy.id AND legacy.priority = 1;
