-- Two small additions (docs/MCP.md).
--   mcp_outcomes.outcome       a sixth end: failed = it was sent to the app and the app answered with an error. Before, that was "ended", which says it was not carried out.
--   mcp_chats.updates_allowed_at   when the person allowed an update of an installed app in this chat of an agent: an agent from outside is asked for it once in each chat.
alter table mcp_outcomes drop constraint mcp_outcomes_outcome_check;
alter table mcp_outcomes add constraint mcp_outcomes_outcome_check check (outcome in ('done', 'denied', 'expired', 'ended', 'unclear', 'failed'));
alter table mcp_chats add column updates_allowed_at timestamptz;
