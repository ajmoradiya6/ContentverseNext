CREATE TABLE xero_bill_links (
 link_request_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
 connection_id uuid NOT NULL REFERENCES integration_connections(connection_id) ON DELETE RESTRICT,
 document_id uuid NOT NULL, source_version_id uuid NOT NULL, workflow_instance_id uuid NOT NULL,
 approval_outcome text NOT NULL CHECK(length(approval_outcome) BETWEEN 1 AND 80),
 contact_id uuid NOT NULL, contact_name text NULL CHECK(contact_name IS NULL OR length(contact_name)<=255),
 account_id uuid NOT NULL, account_code text NULL CHECK(account_code IS NULL OR length(account_code)<=150),
 account_name text NULL CHECK(account_name IS NULL OR length(account_name)<=255),
 invoice_number text NULL CHECK(invoice_number IS NULL OR length(invoice_number)<=100),
 amount numeric(19,4) NOT NULL CHECK(amount>0), invoice_date date NOT NULL, due_date date NULL,
 memo text NULL CHECK(memo IS NULL OR length(memo)<=1000),
 status text NOT NULL DEFAULT 'Pending' CHECK(status IN('Pending','Publishing','Published','Failed','NeedsAttention')),
 external_invoice_id uuid NULL, external_invoice_number text NULL CHECK(external_invoice_number IS NULL OR length(external_invoice_number)<=100),
 remote_status text NULL CHECK(remote_status IS NULL OR length(remote_status)<=100),
 payment_status text NOT NULL DEFAULT 'Unknown' CHECK(payment_status IN('Open','PartiallyPaid','Paid','Failed','Voided','Refunded','Unknown')),
 amount_due numeric(19,4) NULL, total_amount numeric(19,4) NULL,
 document_uri text NULL CHECK(document_uri IS NULL OR length(document_uri)<=2048), last_status_sync_at timestamptz NULL,
 attempt integer NOT NULL DEFAULT 0 CHECK(attempt BETWEEN 0 AND 100), maximum_attempts integer NOT NULL DEFAULT 5 CHECK(maximum_attempts BETWEEN 1 AND 100),
 next_attempt_at timestamptz NOT NULL DEFAULT now(), next_status_sync_at timestamptz NULL,
 lease_owner text NULL CHECK(lease_owner IS NULL OR length(lease_owner)<=200), lease_expires_at timestamptz NULL,
 error_code text NULL CHECK(error_code IS NULL OR length(error_code)<=120), error_message text NULL CHECK(error_message IS NULL OR length(error_message)<=4000),
 created_by text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(), completed_at timestamptz NULL,
 FOREIGN KEY(tenant_id,document_id) REFERENCES documents(tenant_id,document_id) ON DELETE CASCADE,
 FOREIGN KEY(tenant_id,workflow_instance_id) REFERENCES workflow_instances(tenant_id,workflow_instance_id),
 UNIQUE(tenant_id,connection_id,document_id,source_version_id));
CREATE INDEX ix_xero_bill_document ON xero_bill_links(tenant_id,document_id,created_at DESC);
CREATE INDEX ix_xero_bill_due ON xero_bill_links(next_attempt_at,lease_expires_at) WHERE status IN('Pending','Failed');
CREATE INDEX ix_xero_bill_sync ON xero_bill_links(next_status_sync_at,lease_expires_at) WHERE status='Published';
COMMENT ON TABLE xero_bill_links IS 'Approved Contentverse supplier invoices created as Xero ACCPAY bills; payments remain in Xero.';
