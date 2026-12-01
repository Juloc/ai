-- Connect (step A4): the owner's centre (JulOS) asks this app for a key with the scope apps.manage by the connect protocol; this app is the GRANTER. Ported from JulOS (035_app_links.sql), without the sign-in parts.
--   app_links       one link per origin (scheme, host in punycode, port) of the asking app: which entry of ai_apps came out of it, the return address of the last connect (another path needs the owner's tick),
--                   revoked_at (unlinked, or a code was replayed). If the entry goes away the column is emptied.
--   app_link_codes  the one-time code of the exchange: only its hash, 60 seconds, once, bound to the challenge (PKCE) and the return address. payload: the freshly made key, encrypted with the key store
--                   (SecretBox, bound to the link) until the code is redeemed, then emptied. Never plain in the database.
create table app_links (
  id           uuid primary key default gen_random_uuid(),
  origin       text not null,
  name         text not null,
  ai_app_id    uuid references ai_apps (id) on delete set null,
  return_uri   text not null default '',
  linked_at    timestamptz not null default now(),
  revoked_at   timestamptz
);
create unique index app_links_origin on app_links (lower(origin));
create index app_links_ai on app_links (ai_app_id);

create table app_link_codes (
  hash         text primary key,
  link_id      uuid not null references app_links (id) on delete cascade,
  challenge    text not null,
  return_uri   text not null,
  base_url     text not null,
  payload      bytea,
  created_at   timestamptz not null default now(),
  expires_at   timestamptz not null,
  used_at      timestamptz,
  delivered    boolean not null default false
);
create index app_link_codes_link on app_link_codes (link_id);
