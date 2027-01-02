-- The AI programs let into a company (Settings, Connect AI). Only the hash of a key is kept.
-- Additive, and harmless when re-run.
CREATE TABLE IF NOT EXISTS public.ai_connections (
    id SERIAL PRIMARY KEY,
    company_id INTEGER NOT NULL REFERENCES public.companies(id),
    user_id INTEGER NOT NULL REFERENCES public.users(id),
    name VARCHAR(60) NOT NULL,
    key_hash VARCHAR(64) NOT NULL,
    password_mark VARCHAR(128) NOT NULL,
    level VARCHAR(10) NOT NULL,
    paused BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL,
    last_used_at TIMESTAMP WITHOUT TIME ZONE,
    expires_at TIMESTAMP WITHOUT TIME ZONE
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_ai_connections_key ON public.ai_connections (key_hash);
CREATE INDEX IF NOT EXISTS ix_ai_connections_company ON public.ai_connections (company_id);
