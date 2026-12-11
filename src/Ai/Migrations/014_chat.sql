-- The chat of a signed-in person (docs/CHAT.md). New tables, plus two small additions to existing ones.
--   chat_conversations  one per chat of a person; every statement names the owner (user_id). title: the first 60 characters of the first message ('' while the chat is empty); model: "provider/model"; effort: the thinking level or null.
--   chat_messages       user (what the person typed), assistant (an answer; its tokens), tool (one tool step: name, state, the result CAPPED at 8 KB, as data). seq keeps the order.
--                       tool_call_id and tool_input (the arguments as JSON, capped) are kept so that a later turn can hand the earlier tool steps back to the model in the shape its API needs.
--   ai_apps.builtin     a row the app makes itself: the entry "Chat", under which the usage of the chat is booked (usage page, budgets). It has no usable key and the apps page does not list it.
--   mcp_clients.kind    'agent' (made by a person on the agents page) or 'chat' (the built-in agent of one person: the chat runs its tools as this client; unique per person).
create table chat_conversations (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  title       text not null default '' check (length(title) <= 80),
  model       text not null default '' check (length(model) <= 200),
  effort      text check (effort is null or length(effort) <= 20),
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now()
);
create index chat_conversations_user on chat_conversations (user_id, updated_at desc);

create table chat_messages (
  id               uuid primary key,
  seq              bigint generated always as identity,
  conversation_id  uuid not null references chat_conversations (id) on delete cascade,
  role             text not null check (role in ('user', 'assistant', 'tool')),
  text             text not null default '',
  tool_name        text check (tool_name is null or length(tool_name) <= 100),
  tool_state       text check (tool_state is null or length(tool_state) <= 30),
  tool_call_id     text check (tool_call_id is null or length(tool_call_id) <= 100),
  tool_input       text,
  input_tokens     integer,
  output_tokens    integer,
  at               timestamptz not null default now()
);
create index chat_messages_conversation on chat_messages (conversation_id, seq);

alter table ai_apps add column builtin boolean not null default false;
-- an app a person made earlier with the name "Chat" gives the name up (names are unique, ignoring case)
update ai_apps set name = left(name, 50) || ' (app)' where lower(name) = 'chat';
insert into ai_apps (id, name, key_hash, key_hint, active, allowed, rate_per_minute, scopes, builtin)
values ('00000000-0000-7000-8000-00000000c4a7', 'Chat', sha256(convert_to(gen_random_uuid()::text || gen_random_uuid()::text, 'UTF8')), '----', false, array['codex', 'openai', 'anthropic', 'openrouter'], 600, array['ai']::text[], true);

alter table mcp_clients add column kind text not null default 'agent' check (kind in ('agent', 'chat'));
create unique index mcp_clients_chat_person on mcp_clients (user_id) where kind = 'chat';
