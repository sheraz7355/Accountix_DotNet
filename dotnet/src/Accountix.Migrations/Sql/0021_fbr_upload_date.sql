-- FBR gets the date of the upload, not the sales invoice's own: the date (and the company's time) an invoice was sent with.
ALTER TABLE public.fbr_documents ADD COLUMN IF NOT EXISTS fbr_date TIMESTAMP WITHOUT TIME ZONE;
UPDATE public.fbr_documents SET fbr_date = invoice_date
 WHERE fbr_date IS NULL AND status IN ('uploading', 'unconfirmed', 'uploaded', 'cancelled');
CREATE INDEX IF NOT EXISTS ix_fbr_documents_fbr_date ON public.fbr_documents (company_id, fbr_date);
