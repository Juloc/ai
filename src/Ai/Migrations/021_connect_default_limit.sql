-- D-1 (15 Dec): an entry made by connect gets a default monthly limit (ConnectAiKeys.DefaultMonthlyTokens, 5 000 000 tokens). The entries that were made without one get it now; the daily limit, when there is one,
-- is never above the monthly one (the app page checks that), so a larger daily limit lifts the monthly one with it. The owner raises or removes it on the app page as before.
update ai_apps set monthly_tokens = greatest(5000000, coalesce(daily_tokens, 0)) where monthly_tokens is null and connected_app_id is not null;

-- What was told to the admins of the instance, once per key: "limit80:<app>:<month>", "limit100:<app>:<month>", "fallback:<app>:<day>", "state:codex_not_ready". The claim is one insert, so a restart does not tell it again;
-- a "state:" key is given back when the state ends (AdminNotices). Only a key and a time, never a text.
create table admin_notices (
  key     text primary key check (length(key) between 1 and 200),
  sent_at timestamptz not null default now()
);
