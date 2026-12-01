-- Apps and usage (docs/SCOPE.md, step A3). New tables; ai_settings gets the limits per person. Ported from JulOS (026_ai.sql, 034_ai_scopes_person.sql) with the additions of 2026-12-01.
--   ai_apps          the apps that use the gateway. key_hash: SHA-256 of the key (shown once, never stored); key_hint: its last four characters. allowed: providers or single models
--                    ("openai" or "openai/gpt-4.1"). scopes: what the key may do (ai; notify and bindings can be stored, no route yet). Budgets in tokens, empty = no limit.
--                    sensitive: the app handles money, documents or health: it never falls back to a provider that is not trusted. fallback_model: tried once when the provider is at its limit.
--   ai_usage         counters per day, app, provider and model. Never the content of a request or an answer.
--   ai_usage_person  counters per day, person label (X-AI-Person), app, provider and model; the label is stored here and nowhere else.
alter table ai_settings
  add column person_day_tokens bigint check (person_day_tokens is null or person_day_tokens > 0),
  add column person_month_tokens bigint check (person_month_tokens is null or person_month_tokens > 0);

create table ai_apps (
  id              uuid primary key default gen_random_uuid(),
  name            text not null,
  key_hash        bytea not null unique,
  key_hint        text not null,
  active          boolean not null default true,
  allowed         text[] not null,
  daily_tokens    bigint check (daily_tokens is null or daily_tokens > 0),
  monthly_tokens  bigint check (monthly_tokens is null or monthly_tokens > 0),
  rate_per_minute integer not null default 30 check (rate_per_minute between 1 and 600),
  allow_files     boolean not null default false,
  scopes          text[] not null default array['ai']::text[]
                    check (cardinality(scopes) > 0 and scopes <@ array['ai', 'notify', 'bindings']::text[]),
  sensitive       boolean not null default false,
  fallback_model  text check (fallback_model is null or length(fallback_model) <= 200),
  created_at      timestamptz not null default now(),
  last_used_at    timestamptz
);
create unique index ai_apps_name on ai_apps (lower(name));

create table ai_usage (
  day         date not null,
  app_id      uuid not null references ai_apps (id) on delete cascade,
  provider    text not null,
  model       text not null,
  requests    integer not null default 0,
  ok          integer not null default 0,
  failed      integer not null default 0,
  aborted     integer not null default 0,
  tokens_in   bigint not null default 0,
  tokens_out  bigint not null default 0,
  millis      bigint not null default 0,
  primary key (day, app_id, provider, model)
);
create index ai_usage_app on ai_usage (app_id, day);

create table ai_usage_person (
  day         date not null,
  person      text not null check (person ~ '^[A-Za-z0-9_-]{22,64}$'),
  app_id      uuid not null references ai_apps (id) on delete cascade,
  provider    text not null,
  model       text not null,
  requests    integer not null default 0,
  tokens_in   bigint not null default 0,
  tokens_out  bigint not null default 0,
  primary key (day, person, app_id, provider, model)
);
create index ai_usage_person_day on ai_usage_person (person, day);
