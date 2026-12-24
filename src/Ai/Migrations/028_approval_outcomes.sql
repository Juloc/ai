-- How a request of an agent's client ended (docs/MCP.md, ai.approval_wait), kept for 24 hours so a client that lost its call (the app restarted, a short connection) still gets a clear end. New table only.
--   never a value or an answer: the request's id (JulOS's), the client, the tool's name, one of five outcomes and when.
create table mcp_outcomes (
  id         uuid primary key,
  client_id  uuid not null references mcp_clients (id) on delete cascade,
  tool       text not null,
  outcome    text not null check (outcome in ('done', 'denied', 'expired', 'ended', 'unclear')),
  at         timestamptz not null
);
create index mcp_outcomes_client on mcp_outcomes (client_id, at desc);
