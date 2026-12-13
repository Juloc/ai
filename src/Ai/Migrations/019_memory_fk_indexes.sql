-- AI 019: indexes for the two foreign keys of memories, so deleting a chat or a message does not scan the whole table (DATA-02).
create index memories_source on memories (source) where source is not null;
create index memories_source_message on memories (source_message) where source_message is not null;
