-- Suggestion cards (docs/SUGGEST-PLAN.md): the AI proposes a concrete write of an app (first To-Do add_item, Calendar add_entry) as a card; the person's press creates it.
--   suggestions   one card of ONE person (user_id): where it came from (source_kind chat or note, source_id the chat or the note; source_message the tool step of the chat that holds it), the app (origin and the name it had), the tool of the app,
--                 the title and the preview the card shows, the arguments (exactly what the press runs, never what the browser sends), and the state:
--                 proposed (waits for the press), running (the press is being carried out: ONE conditional update, so a press runs once), waiting (JulOS holds it for the person's own approval; proposal is its id there),
--                 done, declined ("Nein"), failed (result_code says why). Every statement names the person (DATA-03); an administrator has no way in. Kept 30 days (the worker removes older ones).
create table suggestions (
  id              uuid primary key,
  user_id         uuid not null references users (id) on delete cascade,
  source_kind     text not null check (source_kind in ('chat', 'note')),
  source_id       uuid not null,
  source_message  uuid,
  app             text not null check (length(app) between 1 and 300),
  app_name        text not null default '' check (length(app_name) <= 100),
  tool            text not null check (length(tool) between 1 and 100),
  title           text not null check (length(title) between 1 and 120),
  arguments       jsonb not null check (jsonb_typeof(arguments) = 'object'),
  preview         text not null default '' check (length(preview) <= 500),
  state           text not null default 'proposed' check (state in ('proposed', 'running', 'waiting', 'done', 'declined', 'failed')),
  proposal        uuid,
  told_gone       boolean not null default false,
  result_code     text check (result_code is null or length(result_code) <= 64),
  created_at      timestamptz not null default now(),
  updated_at      timestamptz not null default now()
);
create index suggestions_source on suggestions (user_id, source_kind, source_id);
create index suggestions_open on suggestions (state, updated_at) where state in ('running', 'waiting');
create index suggestions_age on suggestions (created_at);
