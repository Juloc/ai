-- The providers of the gateway (docs/SCOPE.md, step A2). New tables only.
--   ai_settings     ONE row: the switch of the whole AI (off at the start), the default model ("provider/model") and, from step A3, the limits per person. Only services write it.
--   ai_providers    one row per provider (codex, openai, anthropic, openrouter). sealed_key: the API key, encrypted with the key store of the base (never plain, never shown again, never logged).
--   ai_codex_check  ONE row: the last result of the self-test of the Codex container (docs/CODEX-SIDECAR.md): when, whether all was green, which checks were red, the version the container named.
create table ai_settings (
  id             boolean primary key default true check (id),
  enabled        boolean not null default false,
  default_model  text check (default_model is null or length(default_model) <= 200),
  -- apps stop using Codex when a plan window is used up to this percent (the rest is the owner's own); 0 turns Codex off for apps, 100 reserves nothing
  codex_reserve_percent integer not null default 70 check (codex_reserve_percent between 0 and 100)
);
insert into ai_settings (id) values (true);

create table ai_providers (
  id          text primary key check (id in ('codex', 'openai', 'anthropic', 'openrouter')),
  enabled     boolean not null default false,
  sealed_key  bytea,
  updated_at  timestamptz not null default now()
);

create table ai_codex_check (
  id       boolean primary key default true check (id),
  at       timestamptz not null,
  ok       boolean not null,
  failed   text[] not null default '{}',
  version  text,
  pinned   text not null
);
