-- The morning overview and the evening look back (docs/OVERVIEW-PLAN.md). Two new tables; every statement names the person (DATA-03), an administrator has no way in.
--   daily_note_prefs   the person's switch "enabled" (off by default: no row means off), the two times of day (local, in the person's zone), the zone as it was when the person saved, and the choice of model ("provider/model"; null: the default model).
--   daily_notes        what the AI wrote: one note per person, kind and local day (the unique key is what makes it once a day, also across a restart). tokens: what it cost. Kept 30 days (the worker removes older ones).
create table daily_note_prefs (
  user_id    uuid primary key references users (id) on delete cascade,
  enabled    boolean not null default false,
  morning    time not null default '07:00',
  evening    time not null default '20:00',
  zone       text not null default 'UTC' check (length(zone) between 1 and 100),
  model      text check (model is null or length(model) between 1 and 200),
  updated_at timestamptz not null default now()
);

create table daily_notes (
  id         uuid primary key,
  user_id    uuid not null references users (id) on delete cascade,
  kind       text not null check (kind in ('morning', 'evening')),
  day        date not null,
  text       text not null check (length(text) between 1 and 4000),
  tokens     integer not null default 0,
  created_at timestamptz not null default now(),
  unique (user_id, kind, day)
);
create index daily_notes_user on daily_notes (user_id, created_at desc);
create index daily_notes_age on daily_notes (created_at);
