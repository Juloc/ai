-- The memory of a person (docs/MEMORY-PLAN.md, docs/MEMORY.md). New tables, plus one flag on the providers.
--   memories        one line the AI keeps about ONE person (user_id): a goal, a fact, a preference or a pattern. Every statement names the person (DATA-03); an administrator has no way in.
--                   source: the chat the line came from (null when the person wrote it, or the chat is gone: from_chat tells which); source_message: the proposal card that was pressed.
--                   previous_text: the text before the last change, for the Undo of an edit. deleted_at: the bin (decision 484): 30 days, then AddBinPurge removes the line.
--   memory_prefs    the person's switch "use my memory in chats" (no row: on).
--   ai_providers.trusted   the owner marks a provider whose chats may carry the person's lines (the lines go ONLY to a provider marked here). Not the same as the code rule AiRules.IsTrusted (apps with sensitive data).
create table memories (
  id              uuid primary key,
  user_id         uuid not null references users (id) on delete cascade,
  kind            text not null check (kind in ('goal', 'fact', 'preference', 'pattern')),
  text            text not null check (length(text) between 1 and 300),
  previous_text   text check (previous_text is null or length(previous_text) between 1 and 300),
  source          uuid references chat_conversations (id) on delete set null,
  from_chat       boolean not null default false,
  source_message  uuid references chat_messages (id) on delete set null,
  created_at      timestamptz not null default now(),
  updated_at      timestamptz not null default now(),
  deleted_at      timestamptz
);
create index memories_user on memories (user_id, kind, created_at) where deleted_at is null;
create index memories_bin on memories (deleted_at) where deleted_at is not null;

create table memory_prefs (
  user_id        uuid primary key references users (id) on delete cascade,
  use_in_chats   boolean not null default true
);

alter table ai_providers add column trusted boolean not null default false;
