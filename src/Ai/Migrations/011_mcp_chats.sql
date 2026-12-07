-- A chat of an AI agent (docs/MCP.md, "Chats"): the MCP session of the door. The session id is secret and never stored: only its SHA-256.
-- A chat belongs to one client, ends when the agent ends it (DELETE) or when the client is blocked, re-keyed or deleted, and lives 24 hours at most. Rows older than 7 days are pruned.
create table mcp_chats (
  id          uuid primary key default gen_random_uuid(),
  client_id   uuid not null references mcp_clients (id) on delete cascade,
  hash        bytea not null unique,
  created_at  timestamptz not null default now(),
  ended_at    timestamptz
);
create index mcp_chats_client on mcp_chats (client_id);
