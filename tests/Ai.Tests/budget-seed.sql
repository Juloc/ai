-- Rows for the page budget test (PageBudgetTests): run once (ONE statement), before the pages are asked, with the id of the test person as $1 (not needed here).
-- Made-up data only (SEC-06). The lists of the app have 10 000 rows here, so a page that asks in a loop or draws everything is red.
with made as (
  insert into ai_apps (id, name, key_hash, key_hint, allowed, rate_per_minute)
  select gen_random_uuid(), 'App ' || g, sha256(('made-up-' || g)::bytea), 'abcd', array['fake'], 30 from generate_series(1, 10000) g
  returning id)
insert into ai_usage (day, app_id, provider, model, requests, ok, tokens_in, tokens_out)
select current_date - (row_number() over () % 300)::int, id, 'fake', 'echo', 1, 1, 10, 12 from made
where $1::uuid is not null;
