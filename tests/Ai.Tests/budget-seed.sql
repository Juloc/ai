-- Rows for the page budget test (PageBudgetTests): run once (ONE statement), before the pages are asked, with the id of the test person as $1 (not needed here).
-- Made-up data only (SEC-06). The lists of the app have 10 000 rows here, so a page that asks in a loop or draws everything is red.
with made as (
  insert into ai_apps (id, name, key_hash, key_hint, allowed, rate_per_minute)
  select gen_random_uuid(), 'App ' || g, sha256(('made-up-' || g)::bytea), 'abcd', array['fake'], 30 from generate_series(1, 10000) g
  returning id),
-- the agents page: 10 000 agents (a third of them with the person as owner), three apps each, one waiting request each, and 10 000 lines of history
clients as (
  insert into mcp_clients (name, key_hash, key_hint, user_id)
  select 'Agent ' || g, sha256(('made-up-mcp-' || g)::bytea), 'abcd', case when g % 3 = 0 then $1::uuid end from generate_series(1, 10000) g
  returning id, name),
seen as (
  insert into mcp_client_apps (client_id, app_key, app_name, state, tools)
  select c.id, a.k, a.n, a.s, a.t from clients c cross join (values ('julos', 'JulOS', 'allowed', 7), ('https://notes.example', 'Notes', 'hidden', 0), ('https://cal.example', 'Calendar', 'unreachable', 0)) as a (k, n, s, t)
  returning 1),
waiting as (
  insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool, state)
  select gen_random_uuid(), c.id, c.name, $1::uuid, 'https://notes.example', 'add_item', 'waiting' from clients c where $1::uuid is not null
  returning 1),
calls as (
  insert into mcp_calls (client_name, tool, result)
  select 'Agent ' || g, 'notes_add_item', 'ok' from generate_series(1, 10000) g
  returning 1),
-- the chat page: 10 000 conversations of the person, each with a question and an answer
chats as (
  insert into chat_conversations (id, user_id, title, model, updated_at)
  select gen_random_uuid(), $1::uuid, 'Made-up chat ' || g, 'fake/echo', now() - (g || ' minutes')::interval from generate_series(1, 10000) g where $1::uuid is not null
  returning id),
chat_rows as (
  insert into chat_messages (id, conversation_id, role, text)
  select gen_random_uuid(), c.id, r.role, r.text from chats c cross join (values ('user', 'A made-up question'), ('assistant', 'A made-up answer')) as r (role, text)
  returning 1)
insert into ai_usage (day, app_id, provider, model, requests, ok, tokens_in, tokens_out)
select current_date - (row_number() over () % 300)::int, id, 'fake', 'echo', 1, 1, 10, 12 from made
where $1::uuid is not null;
