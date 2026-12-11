# The chat

A person who holds the permission `ai.chat` (the roles owner and administrator) chats with a model of the providers that are on, in `/chat`. Everything is kept per person: nobody sees, answers in or deletes the chat of another (a chat that is not yours is a 404). Family members come later; the code already treats every chat as one person's.

## What is stored

Migration `014_chat.sql`:

| Table | What |
|---|---|
| `chat_conversations` | `id`, `user_id` (the owner), `title` (at most 80 characters: the first 60 of the first message, empty while the chat is empty), `model` (`provider/model`), `effort`, `created_at`, `updated_at` |
| `chat_messages` | `role` user, assistant or tool; `text`; for a tool step `tool_name`, `tool_state`, `tool_call_id` and `tool_input` (the arguments, capped at 4 KB, kept so a later turn can hand the step back to the model); `input_tokens`, `output_tokens` of an answer; `at`; `seq` for the order |
| `ai_apps` (`builtin`) | the entry **Chat**: the usage of the chat is booked under it, so the usage page and the limits per person see it. It has no usable key and the apps page does not list it. |
| `mcp_clients` (`kind`) | the built-in agent of a person (`kind = 'chat'`, one per person), see "Tools" |

A tool result is stored (and shown to the model) at most **8 KB**; longer results are cut with a mark. The text of a chat is the person's own data: it is never written to the log, and the usage counters hold only numbers.

`ChatRules` (pure) holds the limits and the title rule; `ChatStore` is the Execute-side store the engine uses, and every statement of it names the owner (DATA-03).
