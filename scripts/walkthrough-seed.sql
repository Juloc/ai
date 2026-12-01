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
