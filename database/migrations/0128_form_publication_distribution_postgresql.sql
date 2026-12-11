ALTER TABLE form_publications
    ADD COLUMN publication_key_protected text NULL,
    ADD COLUMN link_rotated_at timestamptz NULL;

COMMENT ON COLUMN form_publications.publication_key_protected IS
    'ASP.NET Data Protection ciphertext for authorized link recovery; the public capability remains SHA-256 hashed for lookup.';
