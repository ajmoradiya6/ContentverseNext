ALTER TABLE form_submissions
    ADD COLUMN receipt_requested boolean NOT NULL DEFAULT false;
