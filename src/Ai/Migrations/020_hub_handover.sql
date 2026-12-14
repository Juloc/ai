-- The handover of the key for apps.manage to JulOS after a one-click install (docs/MCP.md, decision 749). One row per hub origin: key_hash is the hash of the hub key of the link it was done for (a new link or a reconnect makes a new key, so the handover is
-- done again), state is 'done' (JulOS took the key) or 'refused' (the link did not come from the store: never retried). The key that was handed over is NOT kept here or anywhere.
create table hub_handover (
  hub_origin text primary key check (length(hub_origin) between 1 and 300),
  key_hash   text not null check (length(key_hash) between 1 and 200),
  state      text not null check (state in ('done', 'refused')),
  at         timestamptz not null default now()
);
