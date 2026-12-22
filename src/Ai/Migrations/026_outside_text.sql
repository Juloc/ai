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
