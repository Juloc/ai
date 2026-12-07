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
