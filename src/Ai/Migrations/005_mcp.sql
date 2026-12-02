-- The MCP door in this app (step A5, docs/MCP.md): the clients of the owner's AI agents, their history, the switch, and the sources of tools (JulOS first). New tables only.
--   mcp_settings  ONE row: the master switch of /api/mcp/v1 (off at the start: answers 503 mcp_disabled).
--   mcp_clients   one entry per AI client. key_hash: SHA-256 of the key (shown once, never stored). expires_at: optional end date. Blocked or expired clients are refused.
--   mcp_calls     the history: when, which client (its NAME, so the line stays when the client is deleted), which tool, a result code. NEVER an argument or an answer. The newest 5000 stay.
--   mcp_sources   where tools come from. One row per source ('julos'): the address (public and optional inner), whether the local network is allowed, whether this app runs in development (loopback allowed),
--                 and the key JulOS gave by the connect protocol, encrypted with the key store of the base (never plain).
create table mcp_settings (
  id       boolean primary key default true check (id),
  enabled  boolean not null default false
);
insert into mcp_settings (id) values (true);

create table mcp_clients (
  id            uuid primary key default gen_random_uuid(),
  name          text not null check (length(name) between 1 and 60),
  key_hash      bytea not null unique,
  key_hint      text not null,
  active        boolean not null default true,
  expires_at    timestamptz,
  created_at    timestamptz not null default now(),
  last_used_at  timestamptz
);
create unique index mcp_clients_name on mcp_clients (lower(name));

create table mcp_calls (
  id           bigserial primary key,
  at           timestamptz not null default now(),
  client_name  text not null,
  tool         text not null,
  result       text not null
);

create table mcp_sources (
  id          text primary key check (id in ('julos')),
  base        text not null,
  inner_url   text,
  private     boolean not null default false,
  dev         boolean not null default false,
  sealed_key  bytea not null,
  linked_at   timestamptz not null default now()
);
