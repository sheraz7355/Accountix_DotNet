-- The company's own logo picture, kept out of company_info because that row is read on every request.
-- Additive, and harmless when re-run.

CREATE TABLE IF NOT EXISTS public.company_logos (
    id SERIAL PRIMARY KEY,
    company_id INTEGER NOT NULL REFERENCES public.companies(id),
    content BYTEA NOT NULL,
    content_type VARCHAR(40) NOT NULL,
    updated_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_company_logos_company ON public.company_logos (company_id);
-- The picture's main colour (#rrggbb), for the company's name beside it.
ALTER TABLE public.company_logos ADD COLUMN IF NOT EXISTS colour VARCHAR(7);
