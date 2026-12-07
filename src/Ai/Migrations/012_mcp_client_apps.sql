-- What an agent saw of each app at its last tool list (docs/MCP.md, "The page of an agent"). Written by the door when the agent lists its tools; it is a picture "as of the last list", never a live answer.
--   app_key  'julos' for JulOS's own tools, else the origin of the app's connection.
--   state    allowed (the app answered), hidden (JulOS gives this agent no access there: the tools are not listed), unreachable (it did not answer).
--   tools    how many tools the list held for this app (0 unless allowed).
-- A row goes with its client (cascade) and with the app when the next list no longer names it.
create table mcp_client_apps (
  client_id  uuid not null references mcp_clients (id) on delete cascade,
  app_key    text not null,
  app_name   text not null check (length(app_name) between 1 and 80),
  state      text not null check (state in ('allowed', 'hidden', 'unreachable')),
  tools      integer not null default 0 check (tools >= 0),
  seen_at    timestamptz not null default now(),
  primary key (client_id, app_key)
);
