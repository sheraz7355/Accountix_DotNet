-- FBR Digital Invoicing on PRAL's DI API v1.12: the queue of invoices chosen for FBR,
-- buyer and item details FBR needs, reference lists, the activity log, credit-note references.
-- Additive, and harmless when re-run.

ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS seller_province VARCHAR(60);
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS sandbox_token TEXT;
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS live_token TEXT;
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS default_sale_type VARCHAR(120);
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS default_scenario VARCHAR(10);
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS software_reg_no VARCHAR(100);
ALTER TABLE public.fbr_config ADD COLUMN IF NOT EXISTS qr_size_mm NUMERIC(5,1);

CREATE TABLE IF NOT EXISTS public.fbr_documents (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    inv_invoice_id INTEGER REFERENCES public.inv_invoices(id) ON DELETE SET NULL,
    invoice_number VARCHAR(50) NOT NULL,
    customer_name VARCHAR(200),
    invoice_date TIMESTAMP WITHOUT TIME ZONE,
    total_amount NUMERIC(18,2),
    status VARCHAR(20) NOT NULL DEFAULT 'ready',
    invoice_type VARCHAR(20) NOT NULL DEFAULT 'Sale Invoice',
    ref_invoice_no VARCHAR(40),
    reason VARCHAR(100),
    reason_remarks TEXT,
    scenario_id VARCHAR(10),
    environment VARCHAR(20),
    fbr_invoice_number VARCHAR(100),
    fbr_dated VARCHAR(40),
    request_json TEXT,
    value_excl_tax NUMERIC(18,2),
    sales_tax NUMERIC(18,2),
    further_tax NUMERIC(18,2),
    last_error TEXT,
    issues_json TEXT,
    validated_at TIMESTAMP WITHOUT TIME ZONE,
    upload_started_at TIMESTAMP WITHOUT TIME ZONE,
    uploaded_at TIMESTAMP WITHOUT TIME ZONE,
    uploaded_by INTEGER REFERENCES public.users(id),
    cancelled_at TIMESTAMP WITHOUT TIME ZONE,
    cancelled_by INTEGER REFERENCES public.users(id),
    cancel_reason TEXT,
    cancel_approval_ref VARCHAR(100),
    offline_at TIMESTAMP WITHOUT TIME ZONE,
    offline_reason TEXT,
    selected_by INTEGER REFERENCES public.users(id),
    created_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE INDEX IF NOT EXISTS ix_fbr_documents_company_status ON public.fbr_documents (company_id, status, id);
CREATE INDEX IF NOT EXISTS ix_fbr_documents_invoice ON public.fbr_documents (inv_invoice_id);
-- An invoice is in FBR's queue once; a cancelled one may be reported again as a new document.
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_documents_open ON public.fbr_documents (inv_invoice_id) WHERE status <> 'cancelled';

CREATE TABLE IF NOT EXISTS public.fbr_document_lines (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    document_id INTEGER NOT NULL REFERENCES public.fbr_documents(id) ON DELETE CASCADE,
    line_no INTEGER NOT NULL,
    product_id INTEGER,
    hs_code VARCHAR(20),
    description TEXT,
    rate VARCHAR(100),
    uom VARCHAR(100),
    quantity NUMERIC(18,4),
    retail_value NUMERIC(18,2),
    st_withheld NUMERIC(18,2),
    extra_tax NUMERIC(18,2),
    fed NUMERIC(18,2),
    sro_schedule VARCHAR(200),
    sro_item VARCHAR(50),
    sale_type VARCHAR(120)
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_document_lines ON public.fbr_document_lines (document_id, line_no);
CREATE INDEX IF NOT EXISTS ix_fbr_document_lines_company_id ON public.fbr_document_lines (company_id);

CREATE TABLE IF NOT EXISTS public.fbr_buyer_profiles (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    customer_id INTEGER NOT NULL REFERENCES public.inv_customers(id) ON DELETE CASCADE,
    reg_no VARCHAR(30),
    registration_type VARCHAR(20),
    province VARCHAR(60),
    business_name VARCHAR(200),
    address TEXT,
    fbr_status VARCHAR(40),
    checked_at TIMESTAMP WITHOUT TIME ZONE,
    updated_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_buyer_profiles_customer ON public.fbr_buyer_profiles (customer_id);
CREATE INDEX IF NOT EXISTS ix_fbr_buyer_profiles_company_id ON public.fbr_buyer_profiles (company_id);

CREATE TABLE IF NOT EXISTS public.fbr_product_profiles (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    product_id INTEGER NOT NULL REFERENCES public.inv_products(id) ON DELETE CASCADE,
    hs_code VARCHAR(20),
    uom VARCHAR(100),
    sale_type VARCHAR(120),
    rate VARCHAR(100),
    sro_schedule VARCHAR(200),
    sro_item VARCHAR(50),
    retail_price NUMERIC(18,4),
    updated_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_product_profiles_product ON public.fbr_product_profiles (product_id);
CREATE INDEX IF NOT EXISTS ix_fbr_product_profiles_company_id ON public.fbr_product_profiles (company_id);

CREATE TABLE IF NOT EXISTS public.fbr_reference (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    kind VARCHAR(30) NOT NULL,
    lookup VARCHAR(200) NOT NULL DEFAULT '',
    data_json TEXT NOT NULL,
    fetched_at TIMESTAMP WITHOUT TIME ZONE NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_reference ON public.fbr_reference (company_id, kind, lookup);

CREATE TABLE IF NOT EXISTS public.fbr_events (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    document_id INTEGER,
    inv_invoice_id INTEGER,
    invoice_number VARCHAR(50),
    action VARCHAR(40) NOT NULL,
    detail TEXT,
    user_id INTEGER REFERENCES public.users(id),
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_fbr_events_company ON public.fbr_events (company_id, id);
CREATE INDEX IF NOT EXISTS ix_fbr_events_document ON public.fbr_events (document_id, id);

CREATE TABLE IF NOT EXISTS public.fbr_credit_notes (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    sales_return_id INTEGER NOT NULL REFERENCES public.inv_sales_returns(id) ON DELETE CASCADE,
    iris_number VARCHAR(60) NOT NULL,
    iris_date DATE,
    remarks TEXT,
    recorded_by INTEGER REFERENCES public.users(id),
    created_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_fbr_credit_notes_return ON public.fbr_credit_notes (sales_return_id);
CREATE INDEX IF NOT EXISTS ix_fbr_credit_notes_company_id ON public.fbr_credit_notes (company_id);

-- Every call to FBR is kept, also after a cancelled invoice is deleted from the books.
ALTER TABLE public.fbr_invoice_records ALTER COLUMN inv_invoice_id DROP NOT NULL;
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS document_id INTEGER;
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS invoice_number VARCHAR(50);
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS environment VARCHAR(20);
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS http_status INTEGER;
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS kind VARCHAR(10);
ALTER TABLE public.fbr_invoice_records ADD COLUMN IF NOT EXISTS request_sha256 VARCHAR(64);
CREATE INDEX IF NOT EXISTS ix_fbr_invoice_records_document ON public.fbr_invoice_records (document_id, id);
DO $migration$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fbr_invoice_records_inv_invoice_id_fkey' AND confdeltype <> 'n') THEN
        ALTER TABLE public.fbr_invoice_records DROP CONSTRAINT fbr_invoice_records_inv_invoice_id_fkey;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fbr_invoice_records_inv_invoice_id_fkey') THEN
        ALTER TABLE public.fbr_invoice_records ADD CONSTRAINT fbr_invoice_records_inv_invoice_id_fkey
            FOREIGN KEY (inv_invoice_id) REFERENCES public.inv_invoices(id) ON DELETE SET NULL;
    END IF;
END
$migration$;

-- Invoices the old screen recorded as reported stay locked, through the new queue.
INSERT INTO public.fbr_documents (company_id, inv_invoice_id, invoice_number, customer_name, invoice_date, total_amount, status,
                                  environment, fbr_invoice_number, request_json, uploaded_at, uploaded_by, selected_by, created_at)
SELECT DISTINCT ON (r.inv_invoice_id) r.company_id, i.id, i.invoice_number, c.name, i.invoice_date, i.total_amount, 'uploaded',
       COALESCE((SELECT f.environment FROM public.fbr_config f WHERE f.company_id = r.company_id ORDER BY f.id LIMIT 1), 'live'),
       r.fbr_invoice_number, r.request_json, r.submitted_at, r.submitted_by, r.submitted_by, r.created_at
  FROM public.fbr_invoice_records r
  JOIN public.inv_invoices i ON i.id = r.inv_invoice_id
  LEFT JOIN public.inv_customers c ON c.id = i.customer_id
 WHERE r.status = 'success' AND r.kind IS NULL
   AND NOT EXISTS (SELECT 1 FROM public.fbr_documents d WHERE d.inv_invoice_id = r.inv_invoice_id)
 ORDER BY r.inv_invoice_id, r.id;
