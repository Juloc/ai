-- The derived chat id (32 characters, docs/MCP.md "Chats") is kept with the chat, so JulOS can be told when the chat ends after a block, a re-key or a delete (only the SHA-256 of the session id is stored, so it cannot be derived later).
-- It is not secret (JulOS has it); the session id stays unstored. Null for chats made before this script.
alter table mcp_chats add column chat text;
