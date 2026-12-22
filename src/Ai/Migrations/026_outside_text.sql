-- What a chat has read from the apps (docs/CHAT.md, "Text of strangers"). Only additive columns.
--   read_sources     which apps' tools answered into this chat, as "app/tool" (the first three and the latest three, never a content).
--   foreign_sources  the same for answers that held text of strangers (mails, files, calendar entries, web pages, logs, ...). Not empty = the chat is MARKED: every write in it asks the person. Nothing ever empties it.
-- Kept where the chat is: the built-in chat on its conversation row, an agent's chat (MCP session) on mcp_chats, a call without a session on the agent itself (it counts 24 hours from foreign_at / read_at).
alter table chat_conversations add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
alter table mcp_chats add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
alter table mcp_clients add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}', add column read_at timestamptz, add column foreign_at timestamptz;
-- a message of a chat that holds text from outside though it is not a tool step (the daily note a chat goes on from): the model gets it inside the frame
alter table chat_messages add column outside_source text check (outside_source is null or length(outside_source) <= 100);
-- what had been read when a suggestion card was made: the card says where the push came from
alter table suggestions add column read_sources text[] not null default '{}', add column foreign_sources text[] not null default '{}';
-- A chat that already holds answers of apps (or goes on from a note: its first message is an answer) was read into before the marks existed. It counts as marked: in doubt the person is asked. Once, here; from now on a chat is marked as it reads.
update chat_conversations c set read_sources = array['ai/earlier'], foreign_sources = array['ai/earlier']
where exists (select 1 from chat_messages m where m.conversation_id = c.id and m.role = 'tool' and m.tool_name <> 'find_tools' and (m.text like '<outside-data %' or m.text like 'Result shown once, not kept %'))
   or (select m.role from chat_messages m where m.conversation_id = c.id order by m.seq limit 1) = 'assistant';
