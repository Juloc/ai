-- The model choice (docs/DECISIONS.md, 22 Dec).
--   ai_providers.free_only   "Nur Gratis-Modelle" (OpenRouter): paid models are not offered and are refused by the server. Off at the start.
--   ai_model_favorites       the models a person marked with a star; every statement names the person (DATA-03).
alter table ai_providers add column free_only boolean not null default false;

create table ai_model_favorites (
  user_id     uuid not null references users (id) on delete cascade,
  model       text not null check (length(model) between 3 and 200),
  created_at  timestamptz not null default now(),
  primary key (user_id, model)
);
