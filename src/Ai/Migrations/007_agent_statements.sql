-- "AI that acts for a person" (docs/MCP.md): the tools of the apps go through this app with a statement JulOS signs per call (JulOS docs/TOOL-STATEMENTS.md).
--
--   mcp_clients.user_id   the person a client belongs to: the one who made it. JulOS signs a statement for a person (their hub sub), so a client with no person gets none and the apps' tools stay hidden for it.
--                         Clients made before this change have none: nothing is guessed. They get no tools of apps (not_permitted) until their person is set.
--   mcp_approvals         what this app must remember about a request an agent waits for: NEVER a value (JulOS keeps the values, sealed), only which request, which client, which app and tool. It is what lets a worker run an approved
--                         request after the agent's call has ended ("gone"): waiting = the agent's call is open (its heartbeat says so), gone = the call ended, taking = one runner has the request (exactly once), cancel = the client was blocked, deleted or re-keyed, or the door switched off: JulOS is told and the row goes.
alter table mcp_clients add column user_id uuid;

create table mcp_approvals (
  id            uuid primary key,
  client_id     uuid not null,
  client_name   text not null,
  user_id       uuid not null,
  app_origin    text not null,
  tool          text not null,
  state         text not null default 'waiting' check (state in ('waiting', 'gone', 'taking', 'cancel')),
  told_gone     boolean not null default false,
  heartbeat_at  timestamptz not null default now(),
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);
create index mcp_approvals_state on mcp_approvals (state);
