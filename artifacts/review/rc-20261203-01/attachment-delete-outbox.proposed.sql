-- Bản đề xuất để review. Cần tạo migration EF mới sau khi chốt retention và cơ chế lease.
CREATE TABLE attachment_delete_outbox (
    id uuid PRIMARY KEY,
    attachment_id uuid NOT NULL,
    storage_key text NOT NULL UNIQUE,
    available_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL,
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    lease_until timestamptz,
    lease_token uuid,
    completed_at timestamptz,
    dead_lettered_at timestamptz,
    last_failure_code varchar(80),
    CHECK ((lease_until IS NULL) = (lease_token IS NULL))
);

CREATE INDEX ix_attachment_delete_outbox_due
    ON attachment_delete_outbox (available_at, id)
    WHERE completed_at IS NULL AND dead_lettered_at IS NULL;
