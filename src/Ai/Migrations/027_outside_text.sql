-- What a chat has read from the apps (docs/CHAT.md, "Text of strangers"). Only additive columns.
--   read_sources     which apps' tools answered into this chat, as "app/tool" (the first three and the latest three, never a content).
--   foreign_sources  the same for answers that held text of strangers (mails, files, calendar entries, web pages, logs, ...). Not empty = the chat is MARKED: every write in it asks the person. Nothing ever empties it.
-- Kept where the chat is: the built-in chat on its conversation row, an agent's chat (MCP session) on mcp_chats, a call without a session on the agent itself. read_at / foreign_at say when text was last read: for calls without a session it counts 24 hours.
alter table chat_conversations add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
alter table mcp_chats add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}', add column read_at timestamptz, add column foreign_at timestamptz;
alter table mcp_clients add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}', add column read_at timestamptz, add column foreign_at timestamptz;
-- a message of a chat that holds text from outside though it is not a tool step (the daily note a chat goes on from): the model gets it inside the frame
alter table chat_messages add column outside_source text check (outside_source is null or length(outside_source) <= 100);
-- what had been read when a memory line was proposed: that card says where the push came from, too
alter table chat_messages add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
-- what had been read when a suggestion card was made: the card says where the push came from
alter table suggestions add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
-- What happened before the marks existed is not known: in doubt the person is asked. Once, here; from now on a chat is marked as it reads.
--   a conversation with any step of a tool, whatever its text (earlier versions stored answers and errors without a frame), except the steps of the chat's own tools; and one that goes on from a note (its first message is an answer)
update chat_conversations c set read_sources = array['ai/earlier'], foreign_sources = array['ai/earlier']
where exists (select 1 from chat_messages m where m.conversation_id = c.id and m.role = 'tool' and coalesce(m.tool_name, '') not in ('find_tools', 'suggest', 'memory_propose'))
   or (select m.role from chat_messages m where m.conversation_id = c.id order by m.seq limit 1) = 'assistant';
--   the chats of agents that could be used in the last 24 hours (a chat lives 24 hours, so: made in the last 48) and the agents used in the last 24 hours (it counts 24 hours from now)
update mcp_chats set read_sources = array['ai/earlier'], foreign_sources = array['ai/earlier'], read_at = now(), foreign_at = now() where created_at > now() - interval '48 hours';
update mcp_clients set read_sources = array['ai/earlier'], foreign_sources = array['ai/earlier'], read_at = now(), foreign_at = now() where kind = 'agent' and last_used_at > now() - interval '24 hours';
