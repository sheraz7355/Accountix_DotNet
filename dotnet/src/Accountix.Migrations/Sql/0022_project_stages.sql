-- The stages of a project (Grey Structure, Finishing ...): one list per company, and the stage each
-- labelled voucher, invoice and journal line belongs to. Additive, and harmless when re-run.

CREATE TABLE IF NOT EXISTS public.project_stages (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    name VARCHAR(120) NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_project_stages_company_name ON public.project_stages (company_id, lower(name));

ALTER TABLE public.accounting_voucher_lines ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.inv_invoices ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.inv_invoice_items ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.inv_purchase_invoices ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.inv_purchase_invoice_items ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.consumption_vouchers ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.scrap_vouchers ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.stock_adjustment_vouchers ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);
ALTER TABLE public.journal_lines ADD COLUMN IF NOT EXISTS stage_id INTEGER REFERENCES public.project_stages(id);

-- The project cost report reads labelled lines only.
CREATE INDEX IF NOT EXISTS ix_journal_lines_project ON public.journal_lines (company_id, label_id, stage_id) WHERE label_id IS NOT NULL;
