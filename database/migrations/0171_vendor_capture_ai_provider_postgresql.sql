CREATE TABLE vendor_capture_ai_provider (
    singleton_id integer PRIMARY KEY CHECK (singleton_id = 1),
    settings_json jsonb NOT NULL,
    version integer NOT NULL CHECK (version > 0),
    updated_by text NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now()
);
