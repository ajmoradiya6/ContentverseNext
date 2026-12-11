CREATE TABLE assistant_conversations (
    tenant_id text NOT NULL,
    conversation_id uuid NOT NULL,
    user_id text NOT NULL CHECK (length(btrim(user_id)) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, conversation_id)
);

CREATE INDEX ix_assistant_conversations_user_updated
    ON assistant_conversations(tenant_id, user_id, updated_at DESC);

CREATE TABLE assistant_conversation_messages (
    message_sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tenant_id text NOT NULL,
    conversation_id uuid NOT NULL,
    role text NOT NULL CHECK (role IN ('user', 'assistant')),
    message text NOT NULL CHECK (length(message) BETWEEN 1 AND 12000),
    response_kind text NULL CHECK (response_kind IS NULL OR length(response_kind) <= 100),
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, conversation_id)
        REFERENCES assistant_conversations(tenant_id, conversation_id) ON DELETE CASCADE
);

CREATE INDEX ix_assistant_conversation_messages_recent
    ON assistant_conversation_messages(tenant_id, conversation_id, message_sequence DESC);

CREATE TABLE assistant_conversation_references (
    reference_sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tenant_id text NOT NULL,
    conversation_id uuid NOT NULL,
    kind text NOT NULL CHECK (kind IN ('Room', 'Folder', 'Document', 'File', 'Workflow', 'Task', 'Integration')),
    entity_id uuid NOT NULL,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 500),
    room_id uuid NULL,
    parent_id uuid NULL,
    ordinal integer NULL,
    version_number integer NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, conversation_id)
        REFERENCES assistant_conversations(tenant_id, conversation_id) ON DELETE CASCADE
);

CREATE INDEX ix_assistant_conversation_references_recent
    ON assistant_conversation_references(tenant_id, conversation_id, reference_sequence DESC);

COMMENT ON TABLE assistant_conversations IS
    'Permission-scoped AI assistant conversation ownership. Conversation access always requires tenant_id and user_id.';
COMMENT ON TABLE assistant_conversation_messages IS
    'Assistant dialogue only. Document bytes and extracted document text must not be persisted here.';
COMMENT ON TABLE assistant_conversation_references IS
    'Stable Contentverse entity identifiers used for follow-up resolution; authorization is rechecked on every use.';
