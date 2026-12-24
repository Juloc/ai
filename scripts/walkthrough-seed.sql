-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

-- Apps and usage for the pages of the gateway: made-up names, made-up key hashes that no key matches.
insert into ai_apps (id, name, key_hash, key_hint, allowed, daily_tokens, monthly_tokens, rate_per_minute, allow_files, scopes) values
  ('00000000-0000-7000-8000-0000000000b1', 'Notes', '\x00000000000000000000000000000000000000000000000000000000000000b1', 'b1b1', array['fake'], 100000, 2000000, 30, false, array['ai']),
  ('00000000-0000-7000-8000-0000000000b2', 'Recipes with a long name that has to wrap on a phone', '\x00000000000000000000000000000000000000000000000000000000000000b2', 'b2b2', array['fake/echo'], null, null, 60, true, array['ai', 'notify']);
insert into ai_usage (day, app_id, provider, model, requests, ok, tokens_in, tokens_out, millis)
select current_date - n, '00000000-0000-7000-8000-0000000000b1', 'fake', 'echo', 5 + n, 5 + n, 100 * (n + 1), 200 * (n + 1), 900 from generate_series(0, 6) n;
-- the first app may order pictures (not speak), made 12 this month, and reports three tasks, one with a chosen model
update ai_apps set image_day = 40, image_month = 200 where id = '00000000-0000-7000-8000-0000000000b1';
-- the second app has an order, so the walkthrough sees the page with one and the sheet of a provider's models
update ai_apps set model_order = array['fake/echo'] where id = '00000000-0000-7000-8000-0000000000b2';
update ai_usage set images = 12 where app_id = '00000000-0000-7000-8000-0000000000b1' and day = current_date;
insert into ai_app_purposes (app_id, key, kind, name_de, name_en, model) values
  ('00000000-0000-7000-8000-0000000000b1', 'notes.summary', 'text', 'Notiz zusammenfassen', 'Summarise a note', 'fake/echo-big'),
  ('00000000-0000-7000-8000-0000000000b1', 'notes.title', 'text', 'Titel vorschlagen', 'Suggest a title', null),
  ('00000000-0000-7000-8000-0000000000b1', 'notes.cover', 'image', 'Titelbild zeichnen', 'Draw a cover', 'fake/echo');
-- D-5: today's row of Notes was partly answered by the fallback model, so the usage page shows its mark.
update ai_usage set fallback_requests = 2 where day = current_date and app_id = '00000000-0000-7000-8000-0000000000b1';
insert into ai_usage_person (day, person, app_id, provider, model, requests, tokens_in, tokens_out)
values (current_date, 'madeUpPersonLabel0123456789', '00000000-0000-7000-8000-0000000000b1', 'fake', 'echo', 3, 30, 60);

-- Agents for the pages of the MCP door: one with an owner and three apps (one hidden, one not reachable), one without an owner, one blocked, one expired; two waiting requests and some history.
-- Made-up names and key hashes no key matches; ines is linked to the hub (a made-up id), so the choice of an owner has somebody in it.
update users set hub_sub = '6f1c1c8e-7a53-4e4f-9d46-2f3a4b5c6d01' where id = '00000000-0000-7000-8000-0000000000a1';
update mcp_settings set enabled = true;
insert into mcp_clients (id, name, key_hash, key_hint, active, expires_at, last_used_at, user_id) values
  ('00000000-0000-7000-8000-0000000000c1', 'Laptop agent with a long name that has to wrap on a phone', '\x00000000000000000000000000000000000000000000000000000000000000c1', 'c1c1', true, null, now() - interval '4 minutes', '00000000-0000-7000-8000-0000000000a1'),
  ('00000000-0000-7000-8000-0000000000c2', 'Old script', '\x00000000000000000000000000000000000000000000000000000000000000c2', 'c2c2', true, null, now() - interval '3 days', null),
  ('00000000-0000-7000-8000-0000000000c3', 'Night agent', '\x00000000000000000000000000000000000000000000000000000000000000c3', 'c3c3', false, null, now() - interval '9 days', '00000000-0000-7000-8000-0000000000a1'),
  ('00000000-0000-7000-8000-0000000000c4', 'Test agent', '\x00000000000000000000000000000000000000000000000000000000000000c4', 'c4c4', true, now() - interval '12 days', now() - interval '12 days', '00000000-0000-7000-8000-0000000000a1');
insert into mcp_client_apps (client_id, app_key, app_name, state, tools) values
  ('00000000-0000-7000-8000-0000000000c1', 'julos', 'JulOS', 'allowed', 7),
  ('00000000-0000-7000-8000-0000000000c1', 'https://todo.example', 'Todo', 'allowed', 6),
  ('00000000-0000-7000-8000-0000000000c1', 'https://caddy.example', 'Caddy', 'hidden', 0),
  ('00000000-0000-7000-8000-0000000000c1', 'https://finance.example', 'Finance', 'unreachable', 0),
  ('00000000-0000-7000-8000-0000000000c2', 'julos', 'JulOS', 'allowed', 7),
  ('00000000-0000-7000-8000-0000000000c3', 'julos', 'JulOS', 'allowed', 7);
insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool, state) values
  ('00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-0000000000c1', 'Laptop agent with a long name that has to wrap on a phone', '00000000-0000-7000-8000-0000000000a1', 'https://todo.example', 'add_item', 'waiting'),
  ('00000000-0000-7000-8000-0000000000d2', '00000000-0000-7000-8000-0000000000c1', 'Laptop agent with a long name that has to wrap on a phone', '00000000-0000-7000-8000-0000000000a1', 'https://todo.example', 'complete_item', 'gone'),
  ('00000000-0000-7000-8000-0000000000d3', '00000000-0000-7000-8000-0000000000c1', 'Laptop agent with a long name that has to wrap on a phone', '00000000-0000-7000-8000-0000000000a1', 'https://todo.example', 'delete_item', 'taking');
insert into mcp_calls (at, client_name, tool, result) values
  (now() - interval '4 minutes', 'Laptop agent with a long name that has to wrap on a phone', 'todo_add_item', 'approval_waiting'),
  (now() - interval '6 minutes', 'Laptop agent with a long name that has to wrap on a phone', 'julos.host_status', 'ok'),
  (now() - interval '9 minutes', 'Laptop agent with a long name that has to wrap on a phone', 'caddy_read_routes', 'not_permitted'),
  (now() - interval '1 hour', 'Laptop agent with a long name that has to wrap on a phone', 'finance_read_accounts', 'source_unavailable'),
  (now() - interval '3 days', 'Old script', 'todo_read_items', 'not_permitted'),
  (now() - interval '9 days', 'Night agent', 'tools/list', 'client_blocked');

-- Chats for the chat pages: made-up text only. One long conversation with a bold word, a list, a code block, a link, a tool step that waited and one that failed, and two short ones.
-- They belong to the first administrator (the account the walkthrough signs in with).
insert into chat_conversations (id, user_id, title, model, effort, updated_at) select v.id, u.id, v.title, 'fake/echo', 'low', now() - v.ago
from (select id from users where 'admin' = any(roles) order by created_at limit 1) u,
  (values
    ('00000000-0000-7000-8000-0000000000e1'::uuid, 'What can the made-up tools of this example installation do for me', interval '5 minutes'),
    ('00000000-0000-7000-8000-0000000000e2'::uuid, 'Shopping list', interval '2 hours'),
    ('00000000-0000-7000-8000-0000000000e3'::uuid, '', interval '1 day')) as v (id, title, ago);
insert into chat_messages (id, conversation_id, role, text, tool_name, tool_state, tool_call_id, tool_input, input_tokens, output_tokens, at) values
  ('00000000-0000-7000-8000-0000000000f1', '00000000-0000-7000-8000-0000000000e1', 'user', E'What can the made-up tools of this example installation do for me today, in short?', null, null, null, null, null, null, now() - interval '6 minutes'),
  ('00000000-0000-7000-8000-0000000000f2', '00000000-0000-7000-8000-0000000000e1', 'assistant', '', null, null, null, null, 40, 12, now() - interval '6 minutes'),
  ('00000000-0000-7000-8000-0000000000f3', '00000000-0000-7000-8000-0000000000e1', 'tool', E'{"hosts":["example-one","example-two"]}', 'julos.hosts_list', 'ok', 'call_1', '{}', null, null, now() - interval '6 minutes'),
  ('00000000-0000-7000-8000-0000000000f4', '00000000-0000-7000-8000-0000000000e1', 'tool', E'The person did not allow this. Nothing was done.', 'todo_add_item', 'denied', 'call_2', '{"title":"Water the plants"}', null, null, now() - interval '5 minutes'),
  ('00000000-0000-7000-8000-0000000000f5', '00000000-0000-7000-8000-0000000000e1', 'tool', E'The source could not be reached.', 'finance_read_accounts', 'unavailable', 'call_3', '{}', null, null, now() - interval '5 minutes'),
  ('00000000-0000-7000-8000-0000000000f6', '00000000-0000-7000-8000-0000000000e1', 'assistant', E'## Today\n\nThere are **two example hosts**, and I can:\n\n- list them with `julos.hosts_list`\n- add an item to the *to-do* list (it asks you first)\n\n```\nhosts: example-one, example-two\n```\n\nSee [the example page](https://example.com/docs) for more. A link such as [this](http://example.com) is shown as plain text.', null, null, null, null, 220, 95, now() - interval '5 minutes'),
  ('00000000-0000-7000-8000-0000000000f7', '00000000-0000-7000-8000-0000000000e2', 'user', 'Make a short shopping list: bread, milk, apples.', null, null, null, null, null, null, now() - interval '2 hours'),
  ('00000000-0000-7000-8000-0000000000f8', '00000000-0000-7000-8000-0000000000e2', 'assistant', E'1. Bread\n2. Milk\n3. Apples', null, null, null, null, 18, 12, now() - interval '2 hours');

-- The memory of the first administrator for /memory, and a card of the chat that waits for "Merken" (made-up text only): goals, facts, preferences and patterns, one from a chat and one whose chat is gone.
insert into memories (id, user_id, kind, text, source, from_chat, created_at) select v.id, u.id, v.kind, v.text, v.source, v.from_chat, now() - v.ago
from (select id from users where 'admin' = any(roles) order by created_at limit 1) u,
  (values
    ('00000000-0000-7000-8000-0000000000d1'::uuid, 'goal', 'Save 300 euro every month', '00000000-0000-7000-8000-0000000000e2'::uuid, true, interval '5 days'),
    ('00000000-0000-7000-8000-0000000000d2'::uuid, 'goal', 'Run ten kilometres in one go by summer, and keep a plan that is long enough to wrap on a phone screen', null::uuid, false, interval '4 days'),
    ('00000000-0000-7000-8000-0000000000d3'::uuid, 'fact', 'I live in an example town.', null::uuid, false, interval '3 days'),
    ('00000000-0000-7000-8000-0000000000d4'::uuid, 'preference', 'Answer short and in simple sentences.', null::uuid, false, interval '2 days'),
    ('00000000-0000-7000-8000-0000000000d5'::uuid, 'preference', 'Prices in euro, please.', null::uuid, true, interval '1 day'),
    ('00000000-0000-7000-8000-0000000000d6'::uuid, 'pattern', 'Asks for recipes in the evening.', '00000000-0000-7000-8000-0000000000e2'::uuid, true, interval '1 hour')) as v (id, kind, text, source, from_chat, ago);
insert into chat_messages (id, conversation_id, role, text, tool_name, tool_state, tool_call_id, tool_input, at) values
  ('00000000-0000-7000-8000-0000000000f9', '00000000-0000-7000-8000-0000000000e2', 'tool', E'The person is being asked whether to remember this. Nothing is saved unless they agree. Do not say that it is saved.', 'memory_propose', 'proposed', 'call_4', '{"kind":"goal","text":"Cook at home three times a week"}', now() - interval '1 hour' + interval '1 minute');

-- The morning overview and the evening look back of the first administrator (docs/OVERVIEW-PLAN.md): both for today, the newest (the evening) is the card on the overview. Made-up text only.
insert into daily_note_prefs (user_id, enabled, zone) select id, true, 'UTC' from users where 'admin' = any(roles) order by created_at limit 1;
insert into daily_notes (id, user_id, kind, day, text, tokens, created_at) select v.id, u.id, v.kind, (now() at time zone 'UTC')::date, v.text, 120, now() - v.ago
from (select id from users where 'admin' = any(roles) order by created_at limit 1) u,
  (values
    ('00000000-0000-7000-8000-000000000a01'::uuid, 'morning', E'**Good morning.** Today:\n\n- 09:00 Dentist\n- 14:00 Call with the school\n\nDue: pay the water bill, book the train.\n\nStart with the bill, it takes five minutes.', interval '12 hours'),
    ('00000000-0000-7000-8000-000000000a02'::uuid, 'evening', E'You paid the water bill and went to the dentist. The train is still not booked, and the call with the school moved to tomorrow. A short plan for the morning would help: book the train first, then the call.', interval '1 minute')
  ) as v(id, kind, text, ago);

-- The suggestion cards (docs/SUGGEST-PLAN.md) of the first administrator, made-up text only: in the chat "Shopping list" a card that waits for "Anlegen" and in the long chat one that was created; under the evening note of today one that
-- waits for "Anlegen" and one that waits for the approval in JulOS. The tool steps of the chat hold the cards by their id (source_message).
insert into chat_messages (id, conversation_id, role, text, tool_name, tool_state, tool_call_id, tool_input, at) values
  ('00000000-0000-7000-8000-0000000000fa', '00000000-0000-7000-8000-0000000000e2', 'tool', E'A card was shown to the person. Nothing was done yet: the person decides with a button. Do not say that it was done.', 'suggest', 'proposed', 'call_5', '{"tool":"todo_add_item","title":"Add milk to the list","arguments":{"title":"Buy milk"}}', now() - interval '2 hours' + interval '2 minutes'),
  ('00000000-0000-7000-8000-0000000000fb', '00000000-0000-7000-8000-0000000000e1', 'tool', E'A card was shown to the person. Nothing was done yet: the person decides with a button. Do not say that it was done.', 'suggest', 'proposed', 'call_6', '{"tool":"todo_add_item","title":"Water the plants","arguments":{"title":"Water the plants"}}', now() - interval '4 minutes');
insert into suggestions (id, user_id, source_kind, source_id, source_message, app, app_name, tool, title, arguments, preview, state, created_at, updated_at) select v.id, u.id, v.source_kind, v.source_id, v.source_message, 'https://todo.example', 'To-Do', v.tool, v.title, v.args::jsonb, v.preview, v.state, now() - v.ago, now() - v.ago
from (select id from users where 'admin' = any(roles) order by created_at limit 1) u,
  (values
    ('00000000-0000-7000-8000-000000000b01'::uuid, 'chat', '00000000-0000-7000-8000-0000000000e2'::uuid, '00000000-0000-7000-8000-0000000000fa'::uuid, 'add_item', 'Add milk to the list', '{"title":"Buy milk"}', 'title: Buy milk', 'proposed', interval '2 hours'),
    ('00000000-0000-7000-8000-000000000b02'::uuid, 'chat', '00000000-0000-7000-8000-0000000000e1'::uuid, '00000000-0000-7000-8000-0000000000fb'::uuid, 'add_item', 'Water the plants', '{"title":"Water the plants"}', 'title: Water the plants', 'done', interval '4 minutes'),
    ('00000000-0000-7000-8000-000000000b03'::uuid, 'note', '00000000-0000-7000-8000-000000000a02'::uuid, null::uuid, 'add_item', 'Book the train for tomorrow', '{"title":"Book the train","due":"tomorrow"}', E'title: Book the train\ndue: tomorrow', 'proposed', interval '1 minute'),
    ('00000000-0000-7000-8000-000000000b04'::uuid, 'note', '00000000-0000-7000-8000-000000000a02'::uuid, null::uuid, 'add_entry', 'Call with the school, tomorrow at 10:00', '{"title":"Call with the school","start":"tomorrow 10:00"}', E'title: Call with the school\nstart: tomorrow 10:00', 'waiting', interval '1 minute')
  ) as v (id, source_kind, source_id, source_message, tool, title, args, preview, state, ago);
