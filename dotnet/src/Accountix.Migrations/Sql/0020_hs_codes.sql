-- HS codes as a list of their own, each with the unit FBR counts it in; a product has one HS code
-- and, when its own unit is another one, how many HS units one of them is.
CREATE TABLE IF NOT EXISTS public.hs_codes (
    id SERIAL PRIMARY KEY,
    company_id INTEGER REFERENCES public.companies(id),
    code VARCHAR(20) NOT NULL,
    description VARCHAR(300),
    uom VARCHAR(100),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMP WITHOUT TIME ZONE,
    updated_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_hs_codes_company_code ON public.hs_codes (company_id, code);

ALTER TABLE public.fbr_product_profiles ADD COLUMN IF NOT EXISTS uom_factor NUMERIC(18,8);
ALTER TABLE public.fbr_product_profiles ADD COLUMN IF NOT EXISTS factor_from VARCHAR(20);
ALTER TABLE public.fbr_product_profiles ADD COLUMN IF NOT EXISTS factor_to VARCHAR(100);

-- One HS code per product: the one kept beside it for FBR becomes the product's own.
DO $migration$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'fbr_product_profiles' AND column_name = 'hs_code') THEN
        UPDATE public.inv_products p SET hs_code = f.hs_code
          FROM public.fbr_product_profiles f
         WHERE f.product_id = p.id AND COALESCE(f.hs_code, '') <> '' AND p.hs_code IS DISTINCT FROM f.hs_code;
        ALTER TABLE public.fbr_product_profiles DROP COLUMN hs_code;
    END IF;
END
$migration$;

-- The codes products already use; their units are filled in on the HS Codes page.
INSERT INTO public.hs_codes (company_id, code, created_at)
SELECT DISTINCT p.company_id, p.hs_code, now() AT TIME ZONE 'utc' FROM public.inv_products p
 WHERE p.hs_code ~ '^\d{4}\.\d{4}$' AND p.company_id IS NOT NULL
ON CONFLICT (company_id, code) DO NOTHING;
