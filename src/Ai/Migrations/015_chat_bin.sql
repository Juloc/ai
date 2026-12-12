-- The bin of the chats (decision 484, docs/CHAT.md): a deleted chat gets deleted_at and stays 30 days, so the Undo of the toast can bring it back; every read of the chats says "deleted_at is null",
-- and the housekeeping (AddBinPurge) removes the chats that went in more than 30 days ago.
alter table chat_conversations add column deleted_at timestamptz;
create index chat_conversations_bin on chat_conversations (deleted_at) where deleted_at is not null;
